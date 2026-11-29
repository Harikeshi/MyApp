using Microsoft.AspNetCore.Http.Features;

namespace MyApp.Web.Security;

/// <summary>
/// Заголовки защиты браузера для всех ответов и политика CSP для страниц (HTML).
/// Режим CSP: Security:CspMode = report-only (по умолчанию: браузер только сообщает о нарушениях в консоль),
/// enforce (блокирует) или off. Сначала проверьте вход (Turnstile), ленту новостей и чаты в report-only,
/// затем включите enforce: Security__CspMode=enforce.
/// </summary>
public sealed class SecurityHeadersMiddleware
{
    // style-src 'unsafe-inline': React и цвет текста в заметках используют атрибут style.
    // img-src https:: картинки новостей грузятся с сайтов источников. blob: нужен картинкам заметок (грузятся с токеном).
    private const string BaseCsp =
        "default-src 'self'; " +
        "script-src 'self' https://challenges.cloudflare.com; " +
        "style-src 'self' 'unsafe-inline'; " +
        "img-src 'self' blob: data: https:; " +
        "font-src 'self'; " +
        "connect-src 'self' https://challenges.cloudflare.com; " +
        "frame-src https://challenges.cloudflare.com; " +
        "object-src 'none'; base-uri 'self'; form-action 'self'; frame-ancestors 'none'";

    private readonly RequestDelegate _next;
    private readonly string? _cspHeader;
    private readonly string _csp;

    public SecurityHeadersMiddleware(RequestDelegate next, IConfiguration cfg, IHostEnvironment env)
    {
        _next = next;
        _csp = env.IsProduction() ? BaseCsp + "; upgrade-insecure-requests" : BaseCsp;
        _cspHeader = (cfg["Security:CspMode"] ?? "report-only").ToLowerInvariant() switch
        {
            "enforce" => "Content-Security-Policy",
            "off" => null,
            _ => "Content-Security-Policy-Report-Only"
        };
    }

    public Task InvokeAsync(HttpContext ctx)
    {
        ctx.Response.OnStarting(() =>
        {
            var h = ctx.Response.Headers;
            h["X-Content-Type-Options"] = "nosniff";
            h["X-Frame-Options"] = "DENY";
            h["Referrer-Policy"] = "strict-origin-when-cross-origin";
            h["Permissions-Policy"] = "camera=(), microphone=(), geolocation=(), payment=(), usb=()";
            h["Cross-Origin-Opener-Policy"] = "same-origin";
            h["Cross-Origin-Resource-Policy"] = "same-origin";

            // HSTS только по HTTPS (за Nginx схема приходит из X-Forwarded-Proto). Без includeSubDomains и preload:
            // поддомены могут быть на HTTP.
            if (ctx.Request.IsHttps) h["Strict-Transport-Security"] = "max-age=15552000";

            var type = ctx.Response.ContentType ?? "";
            if (_cspHeader is not null && type.StartsWith("text/html", StringComparison.OrdinalIgnoreCase))
                h[_cspHeader] = _csp;

            // ответы API с личными данными не должны оседать в кэше браузера и прокси
            if (!h.ContainsKey("Cache-Control") && type.StartsWith("application/json", StringComparison.OrdinalIgnoreCase))
                h["Cache-Control"] = "no-store";

            return Task.CompletedTask;
        });

        return _next(ctx);
    }
}

/// <summary>Лимит размера тела запроса по адресу: большой только там, где он нужен.</summary>
public sealed class RequestLimitsMiddleware(RequestDelegate next)
{
    private const long Default = 256 * 1024;                 // входы, задачи, проекты, поиск
    private const long NoteText = 12L * 1024 * 1024;         // текст заметки до 10 млн символов
    private const long NoteImage = 5L * 1024 * 1024 + 64 * 1024;

    public Task InvokeAsync(HttpContext ctx)
    {
        var limit = LimitFor(ctx.Request.Path);
        var feature = ctx.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (limit is not null && feature is { IsReadOnly: false })
            feature.MaxRequestBodySize = limit;

        return next(ctx);
    }

    /// <summary>null — не менять (вложения чатов идут через /api, их лимит задаёт Upload:MaxRequestBytes).</summary>
    private static long? LimitFor(PathString path)
    {
        if (path.StartsWithSegments("/api")) return null;
        if (path.StartsWithSegments("/notes/images")) return NoteImage;
        if (path.StartsWithSegments("/notes")) return NoteText;
        return Default;
    }
}
