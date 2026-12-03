using System.Security.Claims;
using Microsoft.Extensions.Options;
using MyApp.Application.Abstractions;
using MyApp.Infrastructure.Auth;
using MyApp.Web.Models;
using MyApp.Web.Security;

namespace MyApp.Web.Endpoints;

/// <summary>
/// Вход, продление и выход, а также публикация открытых ключей подписи.
///
/// Как refresh-токен доходит до клиента:
///  * браузер: в cookie cupboard_rt (HttpOnly, Secure, SameSite=Strict, Path=/auth). Скрипты страницы эту cookie не видят,
///    поэтому XSS не может унести долгую сессию. Токен доступа браузер хранит только в памяти страницы;
///  * мобильное приложение: в теле ответа, дальше в защищённое хранилище устройства.
/// Правило одно: refresh-токен возвращается тем же путём, каким пришёл (cookie в ответ на cookie, тело в ответ на тело).
/// Поэтому скрипт на странице не может «попросить» токен в теле ответа.
/// </summary>
public static class AuthEndpoints
{
    public const string CookieName = "cupboard_rt";
    private const string CsrfHeader = "X-Requested-With";
    private const string CsrfValue = "cupboard-web";

    public static IEndpointRouteBuilder MapAuth(this IEndpointRouteBuilder app)
    {
        var auth = app.MapGroup("/auth").RequireRateLimiting("auth");

        // captcha проверяет тот же CaptchaFilter: адрес /auth/login в его списке защищённых (по окончанию «/login»)
        auth.MapPost("/login", Login).AddEndpointFilter<CaptchaFilter>();
        auth.MapPost("/refresh", Refresh).RequireRateLimiting("refresh");   // вместо строгого лимита «auth» группы
        auth.MapPost("/logout", Logout).RequireRateLimiting("refresh");

        // Открытые ключи для сервисов, проверяющих токены (AiChat). Это публичные данные: подписывать по ним нельзя.
        app.MapGet("/.well-known/openid-configuration", (HttpContext http, IOptions<AuthOptions> options) =>
        {
            // jwks_uri строится по адресу, по которому к нам пришли: AiChat обращается к MyApp напрямую по localhost,
            // и ключи тоже заберёт оттуда, а не через интернет и Nginx.
            var jwksUri = $"{http.Request.Scheme}://{http.Request.Host}/.well-known/jwks.json";
            http.Response.Headers.CacheControl = "public, max-age=300";
            return Results.Json(new
            {
                issuer = options.Value.Issuer,
                jwks_uri = jwksUri,
                id_token_signing_alg_values_supported = new[] { "ES256" }
            });
        }).RequireRateLimiting("api");

        app.MapGet("/.well-known/jwks.json", (HttpContext http, SigningKeyStore keys) =>
        {
            http.Response.Headers.CacheControl = "public, max-age=300";
            return Results.Json(new { keys = keys.Jwks });
        }).RequireRateLimiting("api");

        return app;
    }

    private static async Task<IResult> Login(
        LoginRequest req, HttpContext http, IAuthService auth, IWebHostEnvironment env, CancellationToken ct)
    {
        var result = await auth.LoginAsync(req.Email, req.Password, ct);

        if (!result.Succeeded)
        {
            // detail совпадает со значениями, которые клиент уже умеет показывать (NotAllowed, LockedOut)
            var detail = result.Failure switch
            {
                LoginFailure.LockedOut => "LockedOut",
                LoginFailure.NotConfirmed => "NotAllowed",
                _ => "Failed"
            };
            return Results.Problem(detail: detail, statusCode: StatusCodes.Status401Unauthorized);
        }

        return TokenResponse(http, env, result.Tokens!, viaCookie: req.Client == "web");
    }

    private static async Task<IResult> Refresh(
        RefreshRequest? req, HttpContext http, IAuthService auth, IWebHostEnvironment env, CancellationToken ct)
    {
        var fromBody = req?.RefreshToken;
        var viaCookie = string.IsNullOrEmpty(fromBody);
        var token = viaCookie ? http.Request.Cookies[CookieName] : fromBody;

        // cookie браузер отправляет сам, поэтому для неё нужна защита от запроса с чужого сайта (CSRF)
        if (viaCookie && !PassesCsrfCheck(http))
            return Results.Problem(detail: "Недопустимый источник запроса.", statusCode: StatusCodes.Status403Forbidden);

        var tokens = string.IsNullOrEmpty(token) ? null : await auth.RefreshAsync(token, ct);
        if (tokens is null)
        {
            if (viaCookie) DeleteCookie(http, env);
            return Results.Problem(detail: "Сессия недействительна.", statusCode: StatusCodes.Status401Unauthorized);
        }

        return TokenResponse(http, env, tokens, viaCookie);
    }

    private static async Task<IResult> Logout(
        RefreshRequest? req, HttpContext http, IAuthService auth, IWebHostEnvironment env, CancellationToken ct)
    {
        var cookieToken = http.Request.Cookies[CookieName];
        if (cookieToken is not null && !PassesCsrfCheck(http))
            return Results.Problem(detail: "Недопустимый источник запроса.", statusCode: StatusCodes.Status403Forbidden);

        // Выход работает и без действующего токена доступа: сессию находим по refresh-токену. Иначе человек
        // с истёкшим токеном не мог бы выйти. Повторный выход безвреден.
        var sid = http.User.FindFirstValue("sid") ?? http.User.FindFirstValue(ClaimTypes.Sid);
        await auth.LogoutAsync(req?.RefreshToken ?? cookieToken, Guid.TryParse(sid, out var id) ? id : null, ct);

        DeleteCookie(http, env);
        return Results.NoContent();
    }

    // ---------- вспомогательное ----------

    private static IResult TokenResponse(HttpContext http, IWebHostEnvironment env, AuthTokens tokens, bool viaCookie)
    {
        if (viaCookie)
        {
            http.Response.Cookies.Append(CookieName, tokens.RefreshToken, BuildCookieOptions(http, env, tokens.RefreshExpiresAt));
            return Results.Ok(new { accessToken = tokens.AccessToken, expiresIn = tokens.ExpiresInSeconds });
        }

        return Results.Ok(new
        {
            accessToken = tokens.AccessToken,
            refreshToken = tokens.RefreshToken,
            expiresIn = tokens.ExpiresInSeconds
        });
    }

    private static CookieOptions BuildCookieOptions(HttpContext http, IWebHostEnvironment env, DateTime? expires) => new()
    {
        HttpOnly = true,                                          // недоступна скриптам страницы
        Secure = http.Request.IsHttps || env.IsProduction(),      // уходит только по HTTPS
        SameSite = SameSiteMode.Strict,                           // с чужих сайтов браузер её не отправляет
        Path = "/auth",                                           // отправляется только на /auth/..., не на каждый запрос
        Expires = expires,
        IsEssential = true
    };

    private static void DeleteCookie(HttpContext http, IWebHostEnvironment env) =>
        http.Response.Cookies.Delete(CookieName, BuildCookieOptions(http, env, null));

    /// <summary>
    /// Защита запросов, где браузер подставляет cookie сам. Нужны оба условия: специальный заголовок (чужой сайт
    /// не может его добавить без разрешения CORS, которого у нас нет) и, если браузер прислал Origin, совпадение с нашим адресом.
    /// </summary>
    private static bool PassesCsrfCheck(HttpContext http)
    {
        var log = http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("Auth");

        if (http.Request.Headers[CsrfHeader] != CsrfValue)
        {
            log.LogWarning("CSRF: нет заголовка {Header} на {Path}", CsrfHeader, http.Request.Path);
            return false;
        }

        var origin = http.Request.Headers.Origin.ToString();
        if (origin.Length == 0) return true;
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri)) return false;

        // 1) Origin совпадает с адресом, по которому пришёл запрос (Nginx передал Host и X-Forwarded-Proto);
        if (string.Equals(uri.Scheme, http.Request.Scheme, StringComparison.OrdinalIgnoreCase)
            && string.Equals(uri.Authority, http.Request.Host.Value, StringComparison.OrdinalIgnoreCase))
            return true;

        // 2) или с адресом сайта из настроек (App:BaseUrl): прокси мог не передать схему или Host.
        var baseUrl = http.RequestServices.GetRequiredService<IConfiguration>()["App:BaseUrl"];
        if (Uri.TryCreate(baseUrl, UriKind.Absolute, out var site)
            && string.Equals(uri.Scheme, site.Scheme, StringComparison.OrdinalIgnoreCase)
            && string.Equals(uri.Authority, site.Authority, StringComparison.OrdinalIgnoreCase))
            return true;

        log.LogWarning(
            "CSRF: Origin {Origin} не совпал ни с {Scheme}://{Host}, ни с App:BaseUrl {BaseUrl}. " +
            "Проверьте, что Nginx передаёт Host и X-Forwarded-Proto",
            origin, http.Request.Scheme, http.Request.Host.Value, baseUrl);
        return false;
    }
}
