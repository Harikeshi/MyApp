using System.Security.Claims;
using MyApp.AiChatApi.Services;

namespace MyApp.AiChatApi.Endpoints;

public static class InternalEndpoints
{
    public const string PurgePolicy = "ChatPurge";

    /// <summary>
    /// Служебные адреса для вызовов от сервиса аккаунтов. Снаружи недоступны (сервис слушает только 127.0.0.1, шлюз
    /// пересылает лишь /api/**), и каждый вызов требует служебный токен аккаунтов с узким правом.
    /// </summary>
    public static IEndpointRouteBuilder MapInternal(this IEndpointRouteBuilder app)
    {
        // POST /internal/users/{userId}/purge: удалить чаты, сообщения и файлы пользователя (удаление аккаунта).
        // Токен выдан именно на этого пользователя (claim user): украденный токен не позволит чистить чужие данные.
        app.MapPost("/internal/users/{userId}/purge", async (
                string userId, ClaimsPrincipal caller, ChatDataPurger purger, CancellationToken ct) =>
            {
                if (caller.FindFirstValue("user") != userId)
                    return Results.Problem(detail: "Токен выдан не на этого пользователя.", statusCode: StatusCodes.Status403Forbidden);

                await purger.PurgeAsync(userId, ct);
                return Results.NoContent();
            })
            .RequireAuthorization(PurgePolicy)
            .RequireRateLimiting("internal");

        return app;
    }
}
