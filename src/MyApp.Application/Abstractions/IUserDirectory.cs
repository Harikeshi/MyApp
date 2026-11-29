namespace MyApp.Application.Abstractions;

public record UserInfo(string Id, string Name);

/// <summary>
/// Только имена пользователей по id. Это всё, что нужно модулю «Новости» (авторы комментариев), поэтому он зависит
/// от этого узкого интерфейса: в отдельном сервисе новостей имена приходят по сети (RemoteUserNames), а не из базы аккаунтов.
/// </summary>
public interface IUserNames
{
    /// <summary>Имена по id. Нет пользователя — нет и записи в словаре.</summary>
    Task<IReadOnlyDictionary<string, string>> GetNamesAsync(IReadOnlyCollection<string> ids, CancellationToken ct);
}

/// <summary>Справочник пользователей (реализует Identity в Infrastructure). Почта наружу не отдаётся.</summary>
public interface IUserDirectory : IUserNames
{
    /// <summary>Поиск по имени (часть имени) или по точному адресу почты.</summary>
    Task<IReadOnlyList<UserInfo>> SearchAsync(string query, int take, CancellationToken ct);

    /// <summary>Какие из id существуют.</summary>
    Task<IReadOnlySet<string>> ExistingIdsAsync(IReadOnlyCollection<string> ids, CancellationToken ct);
}
