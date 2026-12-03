using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HostFiltering;
using MyApp.Application.Abstractions;
using MyApp.Infrastructure.Auth;
using MyApp.Web.Internal;
using MyApp.Web.Security;
using Serilog;

namespace MyApp.Web.Extensions;

public static class ServiceCollectionExtensions
{
    public static WebApplicationBuilder AddAppLogging(this WebApplicationBuilder builder)
    {
        builder.Host.UseSerilog((ctx, services, cfg) => cfg
            .ReadFrom.Configuration(ctx.Configuration)
            .ReadFrom.Services(services)
            .Enrich.FromLogContext()
            .WriteTo.Console());

        return builder;
    }

    /// <summary>
    /// К списку AllowedHosts добавляются адреса самого сервера (localhost, 127.0.0.1, [::1]): по ним MyApp вызывают
    /// сервисы на этой же машине. Если в AllowedHosts «*», ничего не меняется.
    /// Снаружи такой Host ничего не даёт: ссылки в письмах строятся из App:BaseUrl, а не из заголовка запроса.
    /// </summary>
    public static IServiceCollection AllowLoopbackHosts(this IServiceCollection services)
    {
        services.PostConfigure<HostFilteringOptions>(o =>
        {
            if (o.AllowedHosts.Count == 0 || o.AllowedHosts.Contains("*")) return;

            // AllowedHosts из настроек это массив фиксированной длины: Add бросает исключение, поэтому список собирается заново
            o.AllowedHosts = o.AllowedHosts
                .Concat(["localhost", "127.0.0.1", "[::1]"])
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        });
        return services;
    }

    public static IServiceCollection AddWebDefaults(this IServiceCollection services, IConfiguration cfg)
    {
        services.AddOpenApi();
        services.AddAuthorization();
        services.AddProblemDetails();          // единый формат ошибок (RFC 9457) для необработанных исключений и пустых 4xx/5xx

        // текущий пользователь для слоя Application
        services.AddHttpContextAccessor();
        services.AddScoped<ICurrentUser, ClaimsCurrentUser>();   // тот же класс, что у сервисов: id из sub

        // проверка запросов и JSON (приоритет словом, а не числом)
        services.AddValidation();
        services.ConfigureHttpJsonOptions(o =>
            o.SerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase)));

        // ключи Data Protection (на сервере: DataProtection__KeysPath=/var/lib/myapp)
        var dataProtection = services.AddDataProtection().SetApplicationName("MyApp");
        var keysPath = cfg["DataProtection:KeysPath"];
        if (!string.IsNullOrEmpty(keysPath))
            dataProtection.PersistKeysToFileSystem(new DirectoryInfo(keysPath));

        // защита эндпоинтов авторизации (сама проверка captcha живёт в Infrastructure: ICaptchaVerifier)
        services.AddScoped<CaptchaFilter>();
        services.AddSingleton<RegistrationGate>();
        services.AddAppRateLimiting();

        // отдельные сервисы (чаты, задачи, новости): пересылка запросов и служебные вызовы между сервисами
        services.AddServiceProxy(cfg);
        services.AddInternalServices(cfg);

        return services;
    }

    public static IServiceCollection AddAppRateLimiting(this IServiceCollection services)
    {
        services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

            // лимит на IP; в тестах значение увеличивается настройкой RateLimit:AuthPerMinute
            o.AddPolicy("auth", http =>
            {
                var limit = http.RequestServices.GetRequiredService<IConfiguration>()
                    .GetValue("RateLimit:AuthPerMinute", 10);

                return RateLimitPartition.GetFixedWindowLimiter(
                    http.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                    _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = limit,
                        Window = TimeSpan.FromMinutes(1),
                        QueueLimit = 0
                    });
            });

            // Обновление сессии (/auth/refresh) и выход идут по cookie, а не по паролю, подбирать тут нечего. Лимит «auth»
            // (10 в минуту на IP) для них слишком тесен: за одним IP мобильного оператора сидят многие, и обновление
            // токена отвечало 429, которое клиент показывал как «Нет связи с сервером».
            o.AddPolicy("refresh", http =>
            {
                var limit = http.RequestServices.GetRequiredService<IConfiguration>()
                    .GetValue("RateLimit:RefreshPerMinute", 120);

                return RateLimitPartition.GetFixedWindowLimiter(
                    "refresh:" + (http.Connection.RemoteIpAddress?.ToString() ?? "unknown"),
                    _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = limit,
                        Window = TimeSpan.FromMinutes(1),
                        QueueLimit = 0
                    });
            });

            // Пересылка в сервисы (чаты, задачи, новости): лимит на пользователя, без входа на IP.
            // Более точные лимиты (картинки, поиск) у самих сервисов.
            o.AddPolicy("api", http => PerUser(http, "RateLimit:ApiPerMinute", 300));

            o.OnRejected = (ctx, ct) =>
            {
                var log = ctx.HttpContext.RequestServices
                    .GetRequiredService<ILoggerFactory>().CreateLogger("RateLimit");
                log.LogWarning("Превышен лимит запросов {Path} с {Ip}",
                    ctx.HttpContext.Request.Path, ctx.HttpContext.Connection.RemoteIpAddress);
                return ValueTask.CompletedTask;
            };
        });

        return services;
    }

    /// <summary>Окно в минуту на пользователя (по id из токена); без токена на IP.</summary>
    private static RateLimitPartition<string> PerUser(HttpContext http, string setting, int defaultLimit)
    {
        var limit = http.RequestServices.GetRequiredService<IConfiguration>().GetValue(setting, defaultLimit);
        var user = http.User.FindFirstValue(ClaimTypes.NameIdentifier);
        var key = user is not null ? $"u:{user}" : $"ip:{http.Connection.RemoteIpAddress}";

        return RateLimitPartition.GetFixedWindowLimiter(
            $"{setting}:{key}",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = limit,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            });
    }
}
