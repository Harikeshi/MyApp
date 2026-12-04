using Yarp.ReverseProxy.Configuration;
using MyApp.Web.Internal;
using Yarp.ReverseProxy.Forwarder;

namespace MyApp.Web.Extensions;

/// <summary>
/// Чаты (MyApp.AiChat.Api), задачи (MyApp.Tasks.Api) и новости (MyApp.News.Api) работают отдельными сервисами. Браузер ходит на тот же адрес, что и за
/// страницей, а запросы пересылаются сервису: CORS и правки Nginx не нужны.
///  * /api/** идёт в сервис чатов (адрес Services__Chat__BaseUrl, по-старому AiChat__BaseUrl);
///  * /news/** идёт в сервис новостей (адрес Services__News__BaseUrl);
///  * /todos, /projects, /notes, /search, /users идут в сервис задач (адрес Services__Tasks__BaseUrl).
/// Пересылаются только эти адреса и только после входа; токен пользователя уходит дальше как есть, и каждый сервис
/// проверяет его САМ (подпись, издатель, адресат), доверия «на слово» к шлюзу нет.
/// </summary>
public static class AiChatProxyExtensions
{
    public static IServiceCollection AddServiceProxy(this IServiceCollection services, IConfiguration cfg)
    {
        var address = InternalServices.ChatUrl(cfg);
        var newsAddress = cfg["Services:News:BaseUrl"] ?? InternalServices.DefaultNewsUrl;
        var tasksAddress = cfg["Services:Tasks:BaseUrl"] ?? InternalServices.DefaultTasksUrl;

        services.AddReverseProxy().LoadFromMemory(
            routes:
            [
                new RouteConfig
                {
                    RouteId = "aichat",
                    ClusterId = "aichat",
                    AuthorizationPolicy = "default",          // без входа дальше не пускаем
                    RateLimiterPolicy = "api",
                    Match = new RouteMatch { Path = "/api/{**catch-all}" }
                },
                new RouteConfig
                {
                    RouteId = "news",
                    ClusterId = "news",
                    AuthorizationPolicy = "default",
                    RateLimiterPolicy = "api",                // лимит на пользователя; свои, более строгие лимиты есть и в самом сервисе
                    Match = new RouteMatch { Path = "/news/{**catch-all}" }
                },
                new RouteConfig
                {
                    RouteId = "tasks-todos",
                    ClusterId = "tasks",
                    AuthorizationPolicy = "default",
                    RateLimiterPolicy = "api",
                    Match = new RouteMatch { Path = "/todos/{**catch-all}" }
                },
                new RouteConfig
                {
                    RouteId = "tasks-projects",
                    ClusterId = "tasks",
                    AuthorizationPolicy = "default",
                    RateLimiterPolicy = "api",
                    Match = new RouteMatch { Path = "/projects/{**catch-all}" }
                },
                new RouteConfig
                {
                    RouteId = "tasks-notes",
                    ClusterId = "tasks",
                    AuthorizationPolicy = "default",
                    RateLimiterPolicy = "api",
                    Match = new RouteMatch { Path = "/notes/{**catch-all}" }
                },
                new RouteConfig
                {
                    RouteId = "tasks-search",
                    ClusterId = "tasks",
                    AuthorizationPolicy = "default",
                    RateLimiterPolicy = "api",
                    Match = new RouteMatch { Path = "/search" }
                },
                new RouteConfig
                {
                    RouteId = "tasks-users",
                    ClusterId = "tasks",
                    AuthorizationPolicy = "default",
                    RateLimiterPolicy = "api",
                    Match = new RouteMatch { Path = "/users" }
                }
            ],
            clusters:
            [
                new ClusterConfig
                {
                    ClusterId = "aichat",
                    Destinations = new Dictionary<string, DestinationConfig>
                    {
                        ["main"] = new() { Address = address }
                    },
                    // Ответ модели приходит одним куском и может идти минуты (длинный ответ на 32 000 токенов —
                    // 10 минут и больше): по умолчанию прокси оборвал бы запрос после 100 секунд ожидания.
                    HttpRequest = new ForwarderRequestConfig { ActivityTimeout = TimeSpan.FromMinutes(30) }
                },
                new ClusterConfig
                {
                    ClusterId = "news",
                    Destinations = new Dictionary<string, DestinationConfig>
                    {
                        ["main"] = new() { Address = newsAddress }
                    },
                    // перевод статьи идёт через модель и может занять около минуты
                    HttpRequest = new ForwarderRequestConfig { ActivityTimeout = TimeSpan.FromMinutes(2) }
                },
                new ClusterConfig
                {
                    ClusterId = "tasks",
                    Destinations = new Dictionary<string, DestinationConfig>
                    {
                        ["main"] = new() { Address = tasksAddress }
                    },
                    // загрузка картинок заметок и большие заметки идут дольше обычного запроса
                    HttpRequest = new ForwarderRequestConfig { ActivityTimeout = TimeSpan.FromMinutes(2) }
                }
            ]);

        return services;
    }

    public static IEndpointRouteBuilder MapAiChatProxy(this IEndpointRouteBuilder app)
    {
        app.MapReverseProxy();
        return app;
    }
}
