using Microsoft.Extensions.Diagnostics.HealthChecks;
using MyApp.Application.Abstractions;
using MyApp.Infrastructure.Auth;

namespace MyApp.Web.Internal;

/// <summary>Где живёт отдельный сервис и откуда брать его открытые ключи (настройки Services:News, Services:Tasks).</summary>
public sealed class ServiceEndpointOptions
{
    public string BaseUrl { get; set; } = "";

    /// <summary>Не задано: BaseUrl + /.well-known/openid-configuration.</summary>
    public string? MetadataAddress { get; set; }
}

public static class InternalServices
{
    public const string DefaultNewsUrl = "http://127.0.0.1:5200";
    public const string DefaultTasksUrl = "http://127.0.0.1:5300";
    public const string DefaultChatUrl = "http://127.0.0.1:5058";

    public const string NewsScheme = "ServiceNews";
    public const string TasksScheme = "ServiceTasks";
    public const string UserNamesPolicy = "UserNames";
    public const string TasksPolicy = "TasksService";

    /// <summary>
    /// Связь с отдельными сервисами (новости, задачи, чаты) в обе стороны.
    ///  * Мы вызываем их (удаление данных пользователя): токен подписываем СВОИМ ключом, они проверят его по нашему JWKS.
    ///  * Они вызывают нас (имена, поиск пользователей): их токен проверяем по ИХ открытым ключам. Приватных ключей
    ///    сервисов у нас нет, поэтому подделать «вызов от новостей» или «от задач» нельзя.
    /// Граница доверия проходит по СХЕМЕ входа, а не по полю scope в токене: scope пишет сам издатель токена, и взломанный
    /// сервис мог бы вписать любой. Поэтому «поиск и проверка существования пользователей» принимаются только от сервиса
    /// задач, а новости получают лишь имена.
    /// </summary>
    public static IServiceCollection AddInternalServices(this IServiceCollection services, IConfiguration cfg)
    {
        var news = Read(cfg, "News", DefaultNewsUrl);
        var tasks = Read(cfg, "Tasks", DefaultTasksUrl);
        var chat = ChatUrl(cfg);

        services.AddAuthentication()
            .AddTrustedJwt(NewsScheme, cfg["Trust:News:Issuer"] ?? "cupboard-news", AuthOptions.MainAudience, MetadataOf(news))
            .AddTrustedJwt(TasksScheme, cfg["Trust:Tasks:Issuer"] ?? "cupboard-tasks", AuthOptions.MainAudience, MetadataOf(tasks));

        services.AddAuthorization(o =>
        {
            // имена: могут спросить и новости, и задачи (имена и так видны всем в комментариях и проектах)
            o.AddPolicy(UserNamesPolicy, p => p
                .AddAuthenticationSchemes(NewsScheme, TasksScheme)
                .RequireAuthenticatedUser()
                .RequireClaim("token_use", ServiceTokenFactory.TokenUse)
                .RequireAssertion(ctx => ctx.User.HasClaim("scope", "users:names") || ctx.User.HasClaim("scope", "users:lookup")));

            // поиск и проверка существования: только сервис задач
            o.AddPolicy(TasksPolicy, p => p
                .AddAuthenticationSchemes(TasksScheme)
                .RequireAuthenticatedUser()
                .RequireClaim("token_use", ServiceTokenFactory.TokenUse)
                .RequireClaim("scope", "users:lookup"));
        });

        // вызовы сервисов: удаление данных пользователя при удалении аккаунта
        services.AddHttpClient<RemoteNewsPurger>(c => Configure(c, news.BaseUrl, TimeSpan.FromSeconds(30)));
        services.AddHttpClient<RemoteTasksPurger>(c => Configure(c, tasks.BaseUrl, TimeSpan.FromSeconds(30)));
        services.AddScoped<IUserDataPurger>(sp => sp.GetRequiredService<RemoteNewsPurger>());
        services.AddScoped<IUserDataPurger>(sp => sp.GetRequiredService<RemoteTasksPurger>());
        // чаты: тот же служебный вызов; на модель запрос не идёт, но файлов может быть много, поэтому минута
        services.AddHttpClient<RemoteChatPurger>(c => Configure(c, chat, TimeSpan.FromSeconds(60)));
        services.AddScoped<IUserDataPurger>(sp => sp.GetRequiredService<RemoteChatPurger>());

        // /health/news и /health/tasks: живы ли сервисы. Отдельно от /health/ready: их сбой не делает приложение «неготовым».
        services.AddHttpClient<NewsServiceHealthCheck>(c => Configure(c, news.BaseUrl, TimeSpan.FromSeconds(5)));
        services.AddHttpClient<TasksServiceHealthCheck>(c => Configure(c, tasks.BaseUrl, TimeSpan.FromSeconds(5)));
        services.AddHttpClient<ChatServiceHealthCheck>(c => Configure(c, chat, TimeSpan.FromSeconds(5)));
        services.AddHealthChecks()
            .AddCheck<NewsServiceHealthCheck>("news", tags: ["news"])
            .AddCheck<TasksServiceHealthCheck>("tasks", tags: ["tasks"])
            .AddCheck<ChatServiceHealthCheck>("chat", tags: ["chat"]);
        return services;
    }

    /// <summary>Адрес сервиса чатов: Services:Chat:BaseUrl, для старых настроек AiChat:BaseUrl.</summary>
    public static string ChatUrl(IConfiguration cfg)
    {
        var url = cfg["Services:Chat:BaseUrl"];
        if (string.IsNullOrWhiteSpace(url)) url = cfg["AiChat:BaseUrl"];
        return string.IsNullOrWhiteSpace(url) ? DefaultChatUrl : url;
    }

    private static ServiceEndpointOptions Read(IConfiguration cfg, string name, string defaultUrl)
    {
        var options = cfg.GetSection($"Services:{name}").Get<ServiceEndpointOptions>() ?? new ServiceEndpointOptions();
        if (string.IsNullOrWhiteSpace(options.BaseUrl)) options.BaseUrl = defaultUrl;
        return options;
    }

    private static string MetadataOf(ServiceEndpointOptions o) =>
        o.MetadataAddress ?? o.BaseUrl.TrimEnd('/') + "/.well-known/openid-configuration";

    private static void Configure(HttpClient client, string baseUrl, TimeSpan timeout)
    {
        client.BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/");
        client.Timeout = timeout;
    }

    /// <summary>Служебные адреса. Снаружи недоступны (см. конвейер), а изнутри требуют токен сервиса.</summary>
    public static IEndpointRouteBuilder MapInternal(this IEndpointRouteBuilder app)
    {
        // POST /internal/users/names { ids } -> { id: имя }; не больше 100 id за раз
        app.MapPost("/internal/users/names", async (IdsRequest req, IUserNames users, CancellationToken ct) =>
        {
            var ids = Clean(req.Ids);
            return Results.Ok(ids.Count == 0 ? new Dictionary<string, string>() : await users.GetNamesAsync(ids, ct));
        }).RequireAuthorization(UserNamesPolicy);

        // POST /internal/users/exist { ids } -> [id, ...]: какие из них существуют (проверка ответственных проекта)
        app.MapPost("/internal/users/exist", async (IdsRequest req, IUserDirectory users, CancellationToken ct) =>
        {
            var ids = Clean(req.Ids);
            return Results.Ok(ids.Count == 0 ? [] : (await users.ExistingIdsAsync(ids, ct)).ToList());
        }).RequireAuthorization(TasksPolicy);

        // POST /internal/users/search { query, take } -> [{ id, name }]: выбор ответственных. Почта наружу не отдаётся.
        app.MapPost("/internal/users/search", async (SearchRequest req, IUserDirectory users, CancellationToken ct) =>
        {
            var query = (req.Query ?? "").Trim();
            if (query.Length < 2 || query.Length > 100) return Results.Ok(Array.Empty<UserInfo>());
            return Results.Ok(await users.SearchAsync(query, Math.Clamp(req.Take, 1, 20), ct));
        }).RequireAuthorization(TasksPolicy);

        return app;
    }

    private static List<string> Clean(List<string>? ids) =>
        (ids ?? []).Where(id => !string.IsNullOrWhiteSpace(id)).Distinct().Take(100).ToList();

    public sealed record IdsRequest(List<string>? Ids);
    public sealed record SearchRequest(string? Query, int Take = 10);
}

/// <summary>Удаление данных пользователя в отдельном сервисе при удалении аккаунта.</summary>
public abstract class RemotePurger(HttpClient http, ServiceTokenFactory tokens, string module, string audience, string scope) : IUserDataPurger
{
    public string Module => module;

    public async Task PurgeAsync(string userId, CancellationToken ct)
    {
        // Токен только на удаление данных ЭТОГО пользователя и на одну минуту: утечка токена почти ничего не даёт.
        using var request = new HttpRequestMessage(HttpMethod.Post, $"internal/users/{Uri.EscapeDataString(userId)}/purge");
        request.Headers.Authorization = new("Bearer", tokens.Create(audience, scope, onBehalfOfUserId: userId));

        using var response = await http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();   // не вышло: аккаунт не удаляется (/account/delete вернёт 503), повтор безопасен
    }
}

public sealed class RemoteNewsPurger(HttpClient http, ServiceTokenFactory tokens)
    : RemotePurger(http, tokens, "news", AuthOptions.NewsAudience, "news:purge");

public sealed class RemoteTasksPurger(HttpClient http, ServiceTokenFactory tokens)
    : RemotePurger(http, tokens, "tasks", AuthOptions.TasksAudience, "tasks:purge");

public sealed class RemoteChatPurger(HttpClient http, ServiceTokenFactory tokens)
    : RemotePurger(http, tokens, "chat", AuthOptions.ChatAudience, "chats:purge");

public abstract class ServiceHealthCheck(HttpClient http, string path, string name) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken ct = default)
    {
        try
        {
            using var response = await http.GetAsync(path, ct);
            return response.IsSuccessStatusCode
                ? HealthCheckResult.Healthy()
                : HealthCheckResult.Degraded($"Сервис {name} ответил {(int)response.StatusCode}");
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            return HealthCheckResult.Unhealthy($"Сервис {name} недоступен", e);
        }
    }
}

public sealed class NewsServiceHealthCheck(HttpClient http) : ServiceHealthCheck(http, "health/news", "новостей");

public sealed class TasksServiceHealthCheck(HttpClient http) : ServiceHealthCheck(http, "health/ready", "задач");

public sealed class ChatServiceHealthCheck(HttpClient http) : ServiceHealthCheck(http, "health/ready", "чатов");
