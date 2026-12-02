using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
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
        services.AddMemoryCache();

        // новости: прикладной слой, собственная база, опрос лент, переводы
        services.AddNewsApplication();
        services.AddNewsModule(cfg, env, migrationsAssembly: typeof(Program).Assembly.GetName().Name!);

        // вход и ключи: общие правила всех отдельных сервисов (ServiceHostExtensions). Принимаются только токены,
        // выданные «для новостей»; собственный ключ сервиса нужен для служебных токенов («дай имена пользователей»).
        services.AddServiceIdentity(cfg, env, ownIssuer: "cupboard-news", audience: AuthOptions.NewsAudience);

        // Служебный адрес удаления данных: только токен аккаунтов с узким правом news:purge.
        services.AddAuthorization(o => o.AddPolicy("NewsPurge", p => p
            .RequireAuthenticatedUser()
            .RequireClaim("token_use", ServiceTokenFactory.TokenUse)
            .RequireClaim("scope", "news:purge")));

        // имена авторов комментариев: у сервиса аккаунтов
        var accounts = cfg.GetSection("Services:Accounts").Get<AccountsServiceOptions>() ?? new AccountsServiceOptions();
        services.AddHttpClient<IUserNames, RemoteUserNames>(c =>
        {
            c.BaseAddress = new Uri(accounts.BaseUrl.TrimEnd('/') + "/");
            c.Timeout = TimeSpan.FromSeconds(5);        // лента не должна зависать из-за аккаунтов
        });

        services.AddNewsRateLimiting();

        var health = services.AddHealthChecks()
            .AddDbContextCheck<NewsDbContext>("database", tags: ["ready"]);
        if (!env.IsEnvironment("Testing"))
            health.AddCheck<MigrationsHealthCheck<NewsDbContext>>("migrations", tags: ["ready"]);

        return services;
    }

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

        app.MapServiceKeys();      // открытые ключи этого сервиса
        app.MapNews();
        app.MapInternal();
        return app;
    }
}
