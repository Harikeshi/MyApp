using System.Net.Http.Json;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using MyApp.Application.Abstractions;
using MyApp.Infrastructure.Auth;

namespace MyApp.Web.Internal;

/// <summary>Где живёт сервис новостей и как ему доверять (настройки Services:News и Trust:News).</summary>
public sealed class NewsServiceOptions
{
    public const string DefaultBaseUrl = "http://127.0.0.1:5200";

    public string BaseUrl { get; set; } = DefaultBaseUrl;

    /// <summary>Откуда брать ОТКРЫТЫЕ ключи сервиса новостей, чтобы проверять его служебные токены.</summary>
    public string? MetadataAddress { get; set; }
}

public static class InternalServices
{
    public const string NewsScheme = "ServiceNews";
    public const string NewsPolicy = "NewsService";

    /// <summary>
    /// Связь с сервисом новостей в обе стороны.
    ///  * Мы вызываем его (удаление данных пользователя): токен подписываем СВОИМ ключом, он проверит по нашему JWKS.
    ///  * Он вызывает нас (имена авторов комментариев): его токен проверяем по ЕГО открытым ключам. Его приватного
    ///    ключа у нас нет, поэтому подделать «вызов от новостей» нельзя, даже зная всё про наш код.
    /// </summary>
    public static IServiceCollection AddInternalServices(this IServiceCollection services, IConfiguration cfg)
    {
        services.AddOptions<NewsServiceOptions>().BindConfiguration("Services:News");
        var news = cfg.GetSection("Services:News").Get<NewsServiceOptions>() ?? new NewsServiceOptions();
        var metadata = news.MetadataAddress ?? news.BaseUrl.TrimEnd('/') + "/.well-known/openid-configuration";

        services.AddAuthentication()
            .AddTrustedJwt(NewsScheme, issuer: cfg["Trust:News:Issuer"] ?? "cupboard-news", audience: AuthOptions.MainAudience, metadataAddress: metadata);

        services.AddAuthorization(o => o.AddPolicy(NewsPolicy, p => p
            .AddAuthenticationSchemes(NewsScheme)
            .RequireAuthenticatedUser()
            .RequireClaim("token_use", ServiceTokenFactory.TokenUse)
            .RequireClaim("scope", "users:names")));          // только узнавать имена, больше ничего

        // вызовы сервиса новостей
        services.AddHttpClient<RemoteNewsPurger>(c => ConfigureClient(c, news.BaseUrl, TimeSpan.FromSeconds(30)));
        services.AddScoped<IUserDataPurger>(sp => sp.GetRequiredService<RemoteNewsPurger>());
        services.AddHttpClient<NewsServiceHealthCheck>(c => ConfigureClient(c, news.BaseUrl, TimeSpan.FromSeconds(5)));

        // /health/news: жив ли сервис новостей. Отдельно от /health/ready: сбой новостей не делает основное приложение «неготовым».
        services.AddHealthChecks().AddCheck<NewsServiceHealthCheck>("news", tags: ["news"]);
        return services;
    }

    private static void ConfigureClient(HttpClient client, string baseUrl, TimeSpan timeout)
    {
        client.BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/");
        client.Timeout = timeout;
    }

    /// <summary>Служебные адреса. Снаружи недоступны (см. конвейер), а изнутри требуют токен сервиса.</summary>
    public static IEndpointRouteBuilder MapInternal(this IEndpointRouteBuilder app)
    {
        // POST /internal/users/names { ids: [...] } -> { id: имя }; не больше 100 id за раз
        app.MapPost("/internal/users/names", async (NamesRequest req, IUserNames users, CancellationToken ct) =>
        {
            var ids = (req.Ids ?? []).Where(id => !string.IsNullOrWhiteSpace(id)).Distinct().Take(100).ToList();
            return Results.Ok(ids.Count == 0 ? new Dictionary<string, string>() : await users.GetNamesAsync(ids, ct));
        }).RequireAuthorization(NewsPolicy);

        return app;
    }

    public sealed record NamesRequest(List<string>? Ids);
}

/// <summary>Удаление данных пользователя в сервисе новостей при удалении аккаунта.</summary>
public sealed class RemoteNewsPurger(HttpClient http, ServiceTokenFactory tokens) : IUserDataPurger
{
    public string Module => "news";

    public async Task PurgeAsync(string userId, CancellationToken ct)
    {
        // Токен только на удаление данных ЭТОГО пользователя и на одну минуту: утечка токена почти ничего не даёт.
        using var request = new HttpRequestMessage(HttpMethod.Post, $"internal/users/{Uri.EscapeDataString(userId)}/purge");
        request.Headers.Authorization = new("Bearer", tokens.Create(
            audience: AuthOptions.NewsAudience, scope: "news:purge", onBehalfOfUserId: userId));

        using var response = await http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();   // не вышло: аккаунт не удаляется (/account/delete вернёт 503), повтор безопасен
    }
}

public sealed class NewsServiceHealthCheck(HttpClient http) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken ct = default)
    {
        try
        {
            using var response = await http.GetAsync("health/news", ct);
            return response.IsSuccessStatusCode
                ? HealthCheckResult.Healthy()
                : HealthCheckResult.Degraded($"Сервис новостей ответил {(int)response.StatusCode}");
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            return HealthCheckResult.Unhealthy("Сервис новостей недоступен", e);
        }
    }
}
