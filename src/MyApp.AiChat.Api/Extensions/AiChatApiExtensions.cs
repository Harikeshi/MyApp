using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using MyApp.AiChatApi.Data;
using MyApp.AiChatApi.Endpoints;
using MyApp.AiChatApi.Services;
using MyApp.AiChatApi.Settings;
using MyApp.Infrastructure.Auth;
using MyApp.Infrastructure.Persistence;

namespace MyApp.AiChatApi.Extensions;

/// <summary>
/// Сервис чатов устроен так же, как задачи и новости: свой процесс на 127.0.0.1, своя база, токены пользователей
/// проверяются по открытым ключам аккаунтов (ServiceHostExtensions), удаление данных идёт служебным вызовом.
/// </summary>
public static class AiChatApiExtensions
{
    public static IServiceCollection AddAiChatApi(
        this IServiceCollection services, IConfiguration cfg, IHostEnvironment env, IWebHostBuilder webHost)
    {
        // Совместимость со старым окружением AiChat: Auth__MetadataAddress / Auth__Issuer описывали сервис аккаунтов.
        // Теперь, как у задач и новостей, это Trust__Accounts__MetadataAddress / Trust__Accounts__Issuer.
        if (string.IsNullOrWhiteSpace(cfg["Trust:Accounts:MetadataAddress"]) && !string.IsNullOrWhiteSpace(cfg["Auth:MetadataAddress"]))
            cfg["Trust:Accounts:MetadataAddress"] = cfg["Auth:MetadataAddress"];

        services.AddControllers();
        services.AddProblemDetails();
        services.AddSingleton(TimeProvider.System);   // нужен общим классам Infrastructure (ServiceTokenFactory)

        // ---------- база ----------
        // Таблицы и история миграций остаются прежними (схема public): существующая база AiChat подходит без изменений.
        if (!env.IsEnvironment("Testing"))
            services.AddDbContext<AiChatDbContext>(o => o.UseNpgsql(cfg.GetConnectionString("Default")));

        // ---------- вход: общие правила всех отдельных сервисов ----------
        // Принимаются только токены пользователя (есть sid) с aud = cupboard-chat. Собственный ключ подписи сервису
        // не нужен: он никого не вызывает, поэтому Auth__KeysDirectory для чатов можно не задавать.
        services.AddServiceIdentity(cfg, env, ownIssuer: "cupboard-chat", audience: AuthOptions.ChatAudience);

        // служебный адрес удаления данных: только токен аккаунтов с узким правом chats:purge
        services.AddAuthorization(o => o.AddPolicy(InternalEndpoints.PurgePolicy, p => p
            .RequireAuthenticatedUser()
            .RequireClaim("token_use", ServiceTokenFactory.TokenUse)
            .RequireClaim("scope", "chats:purge")));

        // ---------- модель (Claude API) ----------
        services.AddOptions<ClaudeSettings>().BindConfiguration(ClaudeSettings.SectionName);
        services.AddHttpClient<ILlmProvider, ClaudeProvider>((sp, http) =>
        {
            var settings = sp.GetRequiredService<IOptions<ClaudeSettings>>().Value;
            if (string.IsNullOrWhiteSpace(settings.BaseUrl))
                throw new InvalidOperationException("Не задан Claude:BaseUrl.");

            http.BaseAddress = new Uri(settings.BaseUrl);
            http.Timeout = TimeSpan.FromMinutes(10);     // длинный ответ модели идёт минуты
        });

        // ---------- файлы и ZIP ----------
        services.AddOptions<StorageSettings>().BindConfiguration(StorageSettings.SectionName);
        services.AddSingleton<IAttachmentStorage, AttachmentStorage>();
        services.AddSingleton<ZipTextExtractor>();
        services.AddScoped<LlmContentBuilder>();
        services.AddScoped<ChatDataPurger>();
        services.AddSingleton<GenerationTracker>();   // какие чаты ждут ответа модели (статус, защита от двойной отправки)

        var storage = cfg.GetSection(StorageSettings.SectionName).Get<StorageSettings>() ?? new StorageSettings();
        services.Configure<FormOptions>(o => o.MultipartBodyLengthLimit = storage.MaxRequestBytes);
        webHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = storage.MaxRequestBytes);

        // ---------- лимиты ----------
        services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            o.AddPolicy("api", http => PerUser(http, "RateLimit:ApiPerMinute", 300));
            o.AddPolicy("internal", http => PerUser(http, "RateLimit:InternalPerMinute", 120));
        });

        // ---------- проверки состояния ----------
        var health = services.AddHealthChecks().AddDbContextCheck<AiChatDbContext>("database", tags: ["ready"]);
        if (!env.IsEnvironment("Testing"))
            health.AddCheck<MigrationsHealthCheck<AiChatDbContext>>("migrations", tags: ["ready"]);

        return services;
    }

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
    public static WebApplication UseAiChatApi(this WebApplication app)
    {
        // ответы с личными данными не кэшируются (файлы сами ставят свои заголовки)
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

    public static IEndpointRouteBuilder MapAiChatApi(this IEndpointRouteBuilder app)
    {
        app.MapHealthChecks("/health", new HealthCheckOptions { Predicate = _ => false });
        app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = r => r.Tags.Contains("ready") });

        app.MapControllers().RequireRateLimiting("api");   // /api/** (каждый контроллер с [Authorize])
        app.MapInternal();
        return app;
    }
}
