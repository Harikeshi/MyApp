namespace MyApp.Infrastructure.Identity;

/// <summary>
/// Refresh-токен: одноразовый «билет» на получение новой пары токенов. В базе лежит только SHA-256 от токена:
/// утечка базы не даёт готовых токенов. Токены одной сессии (входа с одного устройства) образуют цепочку: каждый
/// обмен создаёт следующий токен с тем же SessionId.
/// </summary>
public class RefreshToken
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string UserId { get; set; } = "";

    /// <summary>Сессия (один вход). Попадает в access-токен как claim sid; по ней закрывается вся цепочка.</summary>
    public Guid SessionId { get; set; }

    /// <summary>SHA-256 токена, 64 символа hex.</summary>
    public string TokenHash { get; set; } = "";

    /// <summary>Штамп безопасности пользователя на момент выдачи. Сменили пароль: штамп изменился, токен больше не работает.</summary>
    public string SecurityStamp { get; set; } = "";

    public DateTime SessionStartedAt { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime ExpiresAt { get; set; }

    /// <summary>Когда токен обменяли на следующий. Обмен второй раз (вне окна гонки) означает кражу.</summary>
    public DateTime? UsedAt { get; set; }

    /// <summary>Сессия закрыта (выход, подозрение на кражу).</summary>
    public DateTime? RevokedAt { get; set; }
}
