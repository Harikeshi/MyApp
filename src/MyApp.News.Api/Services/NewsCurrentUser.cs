using System.Security.Claims;
using MyApp.Application.Abstractions;

namespace MyApp.NewsApi.Services;

/// <summary>Текущий пользователь из токена (sub). Токен уже проверен: подпись, издатель, адресат, срок.</summary>
public sealed class NewsCurrentUser(IHttpContextAccessor accessor) : ICurrentUser
{
    public string Id =>
        accessor.HttpContext?.User.FindFirstValue(ClaimTypes.NameIdentifier)
        ?? accessor.HttpContext?.User.FindFirstValue("sub")
        ?? throw new InvalidOperationException("Нет текущего пользователя");
}
