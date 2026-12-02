namespace MyApp.Infrastructure.Auth;

/// <summary>Настройки входа (раздел Auth в конфигурации; на сервере через переменные Auth__...).</summary>
public sealed class AuthOptions
{
    public const string SectionName = "Auth";

    /// <summary>
    /// Кто выдал токен (claim iss). Одна и та же строка должна быть в MyApp и в каждом сервисе, который проверяет токены
    /// (в AiChat: Auth:Issuer). Это просто имя, не адрес.
    /// </summary>
    public string Issuer { get; set; } = "cupboard-accounts";

    /// <summary>
    /// Для кого токен (claim aud). Сервис принимает токен, только если свой aud есть в списке: MyApp читает cupboard-main,
    /// AiChat читает cupboard-chat. У каждого отдельного сервиса (чаты, новости, задачи) свой aud.
    /// </summary>
    public string[] Audiences { get; set; } = [MainAudience, ChatAudience, NewsAudience, TasksAudience];

    public const string MainAudience = "cupboard-main";
    public const string ChatAudience = "cupboard-chat";
    public const string NewsAudience = "cupboard-news";
    public const string TasksAudience = "cupboard-tasks";

    /// <summary>Жизнь токена доступа. Короткая: украденный токен недолго опасен, а клиент продлевает его сам.</summary>
    public int AccessTokenMinutes { get; set; } = 15;

    /// <summary>Жизнь refresh-токена; при каждом продлении отсчёт начинается заново.</summary>
    public int RefreshTokenDays { get; set; } = 30;

    /// <summary>Предел жизни сессии, сколько бы раз её ни продлевали: потом нужен пароль.</summary>
    public int SessionMaxDays { get; set; } = 90;

    /// <summary>
    /// Окно «гонки»: две вкладки одновременно обменивают один refresh-токен. Повторный обмен в течение этих секунд
    /// считается безобидным, позже это признак кражи, и вся сессия закрывается.
    /// </summary>
    public int RefreshReuseGraceSeconds { get; set; } = 30;

    /// <summary>
    /// Каталог с ключами подписи (*.pem, ES256 / P-256). Подписывает самый новый по имени файл, остальные только
    /// проверяют (так делается ротация). Без каталога ключ создаётся временный, и только в Development и Testing.
    /// </summary>
    public string? KeysDirectory { get; set; }
}
