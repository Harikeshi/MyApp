namespace MyApp.Application.Abstractions;

public enum LoginFailure
{
    /// <summary>Неверная почта или пароль (намеренно без уточнения, что именно).</summary>
    InvalidCredentials,

    /// <summary>Слишком много неудачных попыток: вход закрыт на время.</summary>
    LockedOut,

    /// <summary>Пароль верный, но почта не подтверждена.</summary>
    NotConfirmed
}

/// <param name="AccessToken">Короткоживущий JWT: им подписываются запросы к API.</param>
/// <param name="RefreshToken">Одноразовый токен продления сессии (в базе хранится только его хэш).</param>
/// <param name="ExpiresInSeconds">Через сколько секунд истекает AccessToken.</param>
/// <param name="RefreshExpiresAt">Когда истекает RefreshToken (для срока жизни cookie).</param>
public record AuthTokens(string AccessToken, string RefreshToken, int ExpiresInSeconds, DateTime RefreshExpiresAt);

public record LoginResult(AuthTokens? Tokens, LoginFailure? Failure)
{
    public bool Succeeded => Tokens is not null;
}

/// <summary>
/// Вход, продление и выход. Токены выдаёт только этот сервис (только аккаунты владеют приватным ключом подписи).
/// </summary>
public interface IAuthService
{
    Task<LoginResult> LoginAsync(string email, string password, CancellationToken ct);

    /// <summary>Обменивает refresh-токен на новую пару токенов. null — отказ (причину клиенту не раскрываем).</summary>
    Task<AuthTokens?> RefreshAsync(string refreshToken, CancellationToken ct);

    /// <summary>Закрывает сессию. Можно передать refresh-токен, id сессии из access-токена или оба; повторный вызов безвреден.</summary>
    Task LogoutAsync(string? refreshToken, Guid? sessionId, CancellationToken ct);
}
