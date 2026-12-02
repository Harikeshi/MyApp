using Microsoft.AspNetCore.HttpOverrides;
using MyApp.Web.Security;
using Serilog;
using Serilog.Events;

namespace MyApp.Web.Extensions;

public static class WebApplicationExtensions
{
    /// <summary>Конвейер обработки запросов. Порядок важен.</summary>
    public static WebApplication UseAppPipeline(this WebApplication app)
    {
        // настоящий IP и схема клиента за Nginx
        app.UseForwardedHeaders(new ForwardedHeadersOptions
        {
            ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto
        });

        // заголовки защиты браузера и лимиты размера запросов: самыми первыми, чтобы они были и на ошибках
        app.UseMiddleware<SecurityHeadersMiddleware>();
        app.UseMiddleware<RequestLimitsMiddleware>();

        // необработанные исключения и пустые ответы 4xx/5xx превращаются в ProblemDetails (JSON)
        app.UseExceptionHandler();
        app.UseStatusCodePages();

        // /internal/** это вызовы между сервисами одного сервера. Снаружи их быть не должно, даже если Nginx пересылает всё
        // подряд: запрос, пришедший не с этого же сервера (после обработки X-Forwarded-For адрес клиента не loopback),
        // получает 404, как будто адреса нет. Поверх этого каждый вызов всё равно требует служебный токен.
        app.Use(async (ctx, next) =>
        {
            if (ctx.Request.Path.StartsWithSegments("/internal")
                && !(ctx.Connection.RemoteIpAddress is { } ip && System.Net.IPAddress.IsLoopback(ip)))
            {
                ctx.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }
            await next();
        });

        // Закрыты встроенные эндпоинты Identity:
        //  /register : регистрация идёт через /account/register (с именем);
        //  /login и /refresh : выдают «билеты» Identity.Bearer, которые API больше не принимает. Вход идёт через /auth/login
        //  и /auth/refresh (JWT), см. docs/AUTH.md.
        app.Use(async (ctx, next) =>
        {
            var path = ctx.Request.Path;
            if (path.Equals("/register", StringComparison.OrdinalIgnoreCase)
                || path.Equals("/login", StringComparison.OrdinalIgnoreCase)
                || path.Equals("/refresh", StringComparison.OrdinalIgnoreCase))
            {
                ctx.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }
            await next();
        });

        app.UseDefaultFiles();
        app.UseStaticFiles(new StaticFileOptions
        {
            // браузер всегда проверяет, не изменился ли файл (после выкладки не остаётся старого app.js)
            OnPrepareResponse = ctx => ctx.Context.Response.Headers.CacheControl = "no-cache"
        });

        app.UseSerilogRequestLogging(o => o.GetLevel = (ctx, _, ex) =>
            ex is OperationCanceledException && ctx.RequestAborted.IsCancellationRequested ? LogEventLevel.Debug
            : ctx.Request.Path.StartsWithSegments("/health") && ctx.Response.StatusCode < 500 ? LogEventLevel.Verbose
            : ex is not null || ctx.Response.StatusCode >= 500 ? LogEventLevel.Error
            : LogEventLevel.Information);

        // Аутентификация раньше лимитов: лимит «api» считается на пользователя, а не только на IP.
        app.UseAuthentication();
        app.UseRateLimiter();
        app.UseAuthorization();

        if (app.Environment.IsDevelopment())
            app.MapOpenApi();

        return app;
    }

    /// <summary>Предупреждения о небезопасных настройках в рабочей среде (в журнал при запуске).</summary>
    public static WebApplication WarnAboutInsecureSettings(this WebApplication app)
    {
        if (!app.Environment.IsProduction()) return app;
        var log = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Security");

        if ((app.Configuration["AllowedHosts"] ?? "*") == "*")
            log.LogWarning("AllowedHosts = * : задайте адрес сайта (AllowedHosts=sshch.online), иначе принимается любой заголовок Host");
        if ((app.Configuration["Security:CspMode"] ?? "report-only") != "enforce")
            log.LogWarning("CSP работает не в режиме enforce (Security:CspMode): политика только сообщает о нарушениях");
        if (string.IsNullOrEmpty(app.Configuration["App:BaseUrl"]))
            log.LogWarning("App:BaseUrl не задан: ссылки в письмах ведут на localhost, а продление сессии зависит от того, передаёт ли Nginx Host и X-Forwarded-Proto");
        if (string.IsNullOrEmpty(app.Configuration["DataProtection:KeysPath"]))
            log.LogWarning("DataProtection:KeysPath не задан: после перезапуска перестанут работать ссылки подтверждения почты и сброса пароля из уже отправленных писем");

        return app;
    }
}
