using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using MyApp.Application;
using MyApp.Application.Abstractions;
using MyApp.Infrastructure.Auth;
using MyApp.Infrastructure.News;
using MyApp.Infrastructure.Persistence;
using MyApp.NewsApi.Endpoints;
using MyApp.NewsApi.Services;

namespace MyApp.NewsApi.Extensions;

public static class NewsApiExtensions
{
    public static IServiceCollection AddNewsApi(this IServiceCollection services, IConfiguration cfg, IHostEnvironment env)
    {
        services.AddProblemDetails();            // единый формат ошибок (RFC 9457)
        services.AddValidation();
        services.ConfigureHttpJsonOptions(o =>
            o.SerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase)));

        services.AddHttpContextAccessor();
        services.AddMemoryCache();
        services.AddScoped<ICurrentUser, NewsCurrentUser>();

        // ---------- новости: прикладной слой, собственная база, опрос лент, переводы ----------
        services.AddNewsApplication();
        services.AddNewsModule(cfg, env, migrationsAssembly: typeof(Program).Assembly.GetName().Name!);

        // ---------- ключи этого сервиса (для служебных токенов) ----------
        // Это ОТДЕЛЬНЫЙ ключ, не ключ аккаунтов: сервис новостей подписывает им только свои вызовы (например,
        // «дай имена пользователей»). Подделать токен аккаунтов этим ключом нельзя.
        services.AddOptions<AuthOptions>()
            .Configure(o => o.Issuer = "cupboard-news")        // по умолчанию, если в настройках не задано иначе
            .BindConfiguration(AuthOptions.SectionName);
        services.AddSingleton<SigningKeyStore>();
        services.AddSingleton<ServiceTokenFactory>();

        // ---------- имена авторов комментариев: у сервиса аккаунтов ----------
        var accounts = cfg.GetSection("Services:Accounts").Get<AccountsServiceOptions>() ?? new AccountsServiceOptions();
        services.AddHttpClient<IUserNames, RemoteUserNames>(c =>
        {
            c.BaseAddress = new Uri(accounts.BaseUrl.TrimEnd('/') + "/");
            c.Timeout = TimeSpan.FromSeconds(5);        // лента не должна зависать из-за аккаунтов
        });

        // ---------- вход: токены выдаёт сервис аккаунтов ----------
        var metadata = cfg["Trust:Accounts:MetadataAddress"];
        if (string.IsNullOrWhiteSpace(metadata))
        {
            // Закрыто по умолчанию: без адреса ключей сервис не запускается, а не принимает любые токены.
            if (!env.IsEnvironment("Testing"))
                throw new InvalidOperationException(
                    "Не задан Trust:Accounts:MetadataAddress: адрес /.well-known/openid-configuration сервиса аккаунтов (MyApp.Web), " +
                    "например Trust__Accounts__MetadataAddress=http://127.0.0.1:5247/.well-known/openid-configuration");
            metadata = "http://localhost/.well-known/openid-configuration";
        }

        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddTrustedJwt(
                JwtBearerDefaults.AuthenticationScheme,
                issuer: cfg["Trust:Accounts:Issuer"] ?? "cupboard-accounts",
                audience: AuthOptions.NewsAudience,           // принимаются только токены, выданные «для новостей»
                metadataAddress: metadata);

        services.AddAuthorization(o =>
        {
            // Обычные адреса: нужен токен ПОЛЬЗОВАТЕЛЯ. В нём всегда есть sid (id сессии); в служебном токене sid нет.
            o.DefaultPolicy = new AuthorizationPolicyBuilder()
                .RequireAuthenticatedUser()
                .RequireAssertion(ctx => HasSession(ctx.User) && !ctx.User.HasClaim("token_use", ServiceTokenFactory.TokenUse))
                .Build();

            // Служебный адрес удаления данных: только токен аккаунтов с узким правом news:purge.
            o.AddPolicy("NewsPurge", p => p
                .RequireAuthenticatedUser()
                .RequireClaim("token_use", ServiceTokenFactory.TokenUse)
                .RequireClaim("scope", "news:purge"));
        });

        services.AddNewsRateLimiting();

        var health = services.AddHealthChecks()
            .AddDbContextCheck<NewsDbContext>("database", tags: ["ready"]);
        if (!env.IsEnvironment("Testing"))
            health.AddCheck<MigrationsHealthCheck<NewsDbContext>>("migrations", tags: ["ready"]);

        return services;
    }

    internal static bool HasSession(ClaimsPrincipal user) =>
        user.HasClaim(c => c.Type == "sid" || c.Type == ClaimTypes.Sid);

    private static IServiceCollection AddNewsRateLimiting(this IServiceCollection services) =>
        services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

            // комментарии и жалобы (в криптотеме много спама) и переводы (каждый новый перевод это платный запрос к модели):
            // лимит на пользователя, без токена на IP. Тот же лимит есть и в шлюзе, но сервис не должен на него полагаться.
            o.AddPolicy("news-comments", http => PerUser(http, "RateLimit:NewsCommentsPerMinute", 10));
            o.AddPolicy("news-translate", http => PerUser(http, "RateLimit:NewsTranslatePerMinute", 10));
            o.AddPolicy("internal", http => PerUser(http, "RateLimit:InternalPerMinute", 120));
        });

    private static RateLimitPartition<string> PerUser(HttpContext http, string setting, int defaultLimit)
    {
        var limit = http.RequestServices.GetRequiredService<IConfiguration>().GetValue(setting, defaultLimit);
        var user = http.User.FindFirstValue(ClaimTypes.NameIdentifier);
        var key = user is not null ? $"u:{user}" : $"ip:{http.Connection.RemoteIpAddress}";

        return RateLimitPartition.GetFixedWindowLimiter(
            $"{setting}:{key}",
            _ => new FixedWindowRateLimiterOptions { PermitLimit = limit, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 });
    }

    /// <summary>Конвейер запросов. Порядок важен.</summary>
    public static WebApplication UseNewsApi(this WebApplication app)
    {
        // ответы сервиса это JSON с личными данными: в кэш браузера и прокси они не попадают
        app.Use((ctx, next) =>
        {
            ctx.Response.OnStarting(() =>
            {
                ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
                if (!ctx.Response.Headers.ContainsKey("Cache-Control")) ctx.Response.Headers["Cache-Control"] = "no-store";
                return Task.CompletedTask;
            });
            return next();
        });

        app.UseExceptionHandler();
        app.UseStatusCodePages();

        app.UseAuthentication();   // раньше лимитов: лимит считается на пользователя
        app.UseRateLimiter();
        app.UseAuthorization();
        return app;
    }

    public static IEndpointRouteBuilder MapNewsApi(this IEndpointRouteBuilder app)
    {
        // процесс жив / сервис готов (база доступна, миграции применены) / источники новостей обновляются
        app.MapHealthChecks("/health", new HealthCheckOptions { Predicate = _ => false });
        app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = r => r.Tags.Contains("ready") });
        app.MapHealthChecks("/health/news", new HealthCheckOptions { Predicate = r => r.Tags.Contains("news") });

        // Открытые ключи ЭТОГО сервиса: по ним сервис аккаунтов проверяет его служебные токены. Публичные данные.
        app.MapGet("/.well-known/openid-configuration", (HttpContext http, IOptions<AuthOptions> options) =>
        {
            http.Response.Headers.CacheControl = "public, max-age=300";
            return Results.Json(new
            {
                issuer = options.Value.Issuer,
                jwks_uri = $"{http.Request.Scheme}://{http.Request.Host}/.well-known/jwks.json",
                id_token_signing_alg_values_supported = new[] { "ES256" }
            });
        });
        app.MapGet("/.well-known/jwks.json", (HttpContext http, SigningKeyStore keys) =>
        {
            http.Response.Headers.CacheControl = "public, max-age=300";
            return Results.Json(new { keys = keys.Jwks });
        });

        app.MapNews();
        app.MapInternal();
        return app;
    }
}
