using System.Security.Claims;
using MyApp.Infrastructure.Persistence;

namespace MyApp.NewsApi.Endpoints;

public static class InternalEndpoints
{
    /// <summary>
    /// Служебные адреса для вызовов от сервиса аккаунтов. Снаружи они недоступны (сервис слушает только 127.0.0.1, а шлюз
    /// пересылает лишь /news/**), и каждый вызов всё равно требует служебный токен аккаунтов.
    /// </summary>
    public static IEndpointRouteBuilder MapInternal(this IEndpointRouteBuilder app)
    {
        // POST /internal/users/{userId}/purge: удалить комментарии и жалобы пользователя (вызывается при удалении аккаунта).
        // Токен выдан именно на этого пользователя (claim user): украденный токен не позволит чистить чужие данные.
        app.MapPost("/internal/users/{userId}/purge", async (
                string userId, ClaimsPrincipal caller, NewsDataPurger purger, CancellationToken ct) =>
            {
                if (caller.FindFirstValue("user") != userId)
                    return Results.Problem(detail: "Токен выдан не на этого пользователя.", statusCode: StatusCodes.Status403Forbidden);

                await purger.PurgeAsync(userId, ct);
                return Results.NoContent();
            })
            .RequireAuthorization("NewsPurge")
            .RequireRateLimiting("internal");

        return app;
    }
}
