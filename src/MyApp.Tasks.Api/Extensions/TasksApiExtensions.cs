using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using MyApp.Application;
using MyApp.Application.Abstractions;
using MyApp.Infrastructure.Auth;
using MyApp.Infrastructure.Persistence;
using MyApp.Infrastructure.Tasks;
using MyApp.TasksApi.Endpoints;
using MyApp.TasksApi.Services;

namespace MyApp.TasksApi.Extensions;

public static class TasksApiExtensions
{
    public static IServiceCollection AddTasksApi(this IServiceCollection services, IConfiguration cfg, IHostEnvironment env)
    {
        services.AddProblemDetails();            // единый формат ошибок (RFC 9457)
        services.AddValidation();
        services.ConfigureHttpJsonOptions(o =>
            o.SerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase)));
        services.AddMemoryCache();

        // задачи, проекты, заметки, поиск: прикладной слой и собственная база
        services.AddTasksApplication();
        services.AddTasksModule(cfg, env, migrationsAssembly: typeof(Program).Assembly.GetName().Name!);

        // вход и ключи: общие правила всех отдельных сервисов (ServiceHostExtensions)
        services.AddServiceIdentity(cfg, env, ownIssuer: "cupboard-tasks", audience: AuthOptions.TasksAudience);

        // Служебный адрес удаления данных: только токен аккаунтов с узким правом tasks:purge.
        services.AddAuthorization(o => o.AddPolicy("TasksPurge", p => p
            .RequireAuthenticatedUser()
            .RequireClaim("token_use", ServiceTokenFactory.TokenUse)
            .RequireClaim("scope", "tasks:purge")));

        // справочник пользователей (имена, существование, поиск): у сервиса аккаунтов
        var accounts = cfg.GetSection("Services:Accounts").Get<AccountsServiceOptions>() ?? new AccountsServiceOptions();
        services.AddHttpClient<IUserDirectory, RemoteUserDirectory>(c =>
        {
            c.BaseAddress = new Uri(accounts.BaseUrl.TrimEnd('/') + "/");
            c.Timeout = TimeSpan.FromSeconds(5);
        });

        services.AddTasksRateLimiting();

        var health = services.AddHealthChecks()
            .AddDbContextCheck<TasksDbContext>("database", tags: ["ready"]);
        if (!env.IsEnvironment("Testing"))
            health.AddCheck<MigrationsHealthCheck<TasksDbContext>>("migrations", tags: ["ready"]);

        return services;
    }

    private static IServiceCollection AddTasksRateLimiting(this IServiceCollection services) =>
        services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

            // Лимиты на пользователя (без токена на IP). Те же лимиты есть и в шлюзе, но сервис не должен на них полагаться.
            o.AddPolicy("api", http => PerUser(http, "RateLimit:ApiPerMinute", 300));
            o.AddPolicy("upload", http => PerUser(http, "RateLimit:UploadPerMinute", 20));      // тяжёлые запросы: картинки заметок
            o.AddPolicy("search", http => PerUser(http, "RateLimit:SearchPerMinute", 60));      // подстрока в базе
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
    public static WebApplication UseTasksApi(this WebApplication app)
    {
        // ответы сервиса это JSON с личными данными: в кэш браузера и прокси они не попадают (картинки заметок сами ставят свой кэш)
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

        app.UseMiddleware<RequestLimitsMiddleware>();
        app.UseExceptionHandler();
        app.UseStatusCodePages();

        app.UseAuthentication();   // раньше лимитов: лимит считается на пользователя
        app.UseRateLimiter();
        app.UseAuthorization();
        return app;
    }

    public static IEndpointRouteBuilder MapTasksApi(this IEndpointRouteBuilder app)
    {
        app.MapHealthChecks("/health", new HealthCheckOptions { Predicate = _ => false });
        app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = r => r.Tags.Contains("ready") });

        app.MapServiceKeys();      // открытые ключи этого сервиса
        app.MapTodos();
        app.MapProjects();
        app.MapNotes();
        app.MapSearch();
        app.MapInternal();
        return app;
    }
}
