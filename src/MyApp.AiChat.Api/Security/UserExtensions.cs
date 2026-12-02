using System.Security.Claims;

namespace MyApp.AiChatApi.Security;

public static class UserExtensions
{
    /// <summary>Id пользователя MyApp (AspNetUsers.Id) из проверенного токена (sub).</summary>
    public static string GetUserId(this ClaimsPrincipal user) =>
        user.FindFirstValue(ClaimTypes.NameIdentifier)
        ?? user.FindFirstValue("sub")
        ?? throw new InvalidOperationException("В токене нет идентификатора пользователя.");
}
