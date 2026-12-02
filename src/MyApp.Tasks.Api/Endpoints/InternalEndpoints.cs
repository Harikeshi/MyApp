using System.Security.Claims;
using MyApp.Infrastructure.Persistence;

namespace MyApp.TasksApi.Endpoints;

public static class InternalEndpoints
{
    /// <summary>
    /// Служебные адреса для вызовов от сервиса аккаунтов. Снаружи они недоступны (сервис слушает только 127.0.0.1, а шлюз
    /// пересылает лишь адреса задач), и каждый вызов всё равно требует служебный токен аккаунтов.
    /// </summary>
    public static IEndpointRouteBuilder MapInternal(this IEndpointRouteBuilder app)
    {
        // POST /internal/users/{userId}/purge: удалить задачи, проекты, заметки и картинки пользователя (удаление аккаунта).
        // Токен выдан именно на этого пользователя (claim user): украденный токен не позволит чистить чужие данные.
        app.MapPost("/internal/users/{userId}/purge", async (
                string userId, ClaimsPrincipal caller, TasksDataPurger purger, CancellationToken ct) =>
            {
                if (caller.FindFirstValue("user") != userId)
                    return Results.Problem(detail: "Токен выдан не на этого пользователя.", statusCode: StatusCodes.Status403Forbidden);

                await purger.PurgeAsync(userId, ct);
                return Results.NoContent();
            })
            .RequireAuthorization("TasksPurge")
            .RequireRateLimiting("internal");

        return app;
    }
}
