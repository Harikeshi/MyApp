namespace MyApp.AiChatApi.Settings;

public sealed class ClaudeSettings
{
    public const string SectionName = "Claude";
    /// <summary>Полный адрес Messages API. Anthropic напрямую: https://api.anthropic.com/v1/messages.</summary>
    public string BaseUrl { get; set; } = "https://api.anthropic.com/v1/messages";

    /// <summary>Ключ API (Claude Console). Задаётся только переменной окружения Claude__ApiKey.</summary>
    public string ApiKey { get; set; } = string.Empty;

    /// <summary>false: заголовок x-api-key (Anthropic). true: Authorization: Bearer (если запросы идут через шлюз).</summary>
    public bool UseBearerAuth { get; set; }

    public string AnthropicVersion { get; set; } = "2023-06-01";
    /// <summary>
    /// Максимум токенов в одном ответе модели. Не больше предела самой модели, иначе API вернёт 400.
    /// Если ответ упирается в лимит, он помечается как оборванный и его можно продолжить.
    /// </summary>
    public int MaxTokens { get; set; } = 8192;

    /// <summary>
    /// Кэширование начала запроса (cache_control): история и файлы чата, уже отправленные раньше, читаются из кэша
    /// примерно за 10% цены. Кэш живёт около 5 минут после последнего обращения. false — выключить
    /// (например, если шлюз не пропускает cache_control).
    /// </summary>
    public bool PromptCaching { get; set; } = true;

    /// <summary>
    /// Сколько живёт кэш начала запроса: "5m" (по умолчанию; запись в кэш стоит 1,25 от цены входа) или "1h"
    /// (запись стоит 2 от цены входа, зато кэш переживает паузы до часа). Если между сообщениями в чате бывает
    /// больше 5 минут (ответ идёт долго, вы читаете и правите), кэш каждый раз пропадает, и весь контекст
    /// оплачивается заново: тогда "1h" выгоднее.
    /// </summary>
    public string PromptCacheTtl { get; set; } = "5m";

    /// <summary>Сколько минут максимум ждать полный ответ модели (поток обрывается, полученное сохраняется).</summary>
    public int RequestTimeoutMinutes { get; set; } = 20;

    /// <summary>
    /// Получать ответ потоком (SSE). Так виден ход генерации, а при обрыве остаётся всё, что успело прийти.
    /// false — один ответ целиком, как раньше (на случай, если шлюз не пропускает потоковые ответы).
    /// </summary>
    public bool Streaming { get; set; } = true;
}
