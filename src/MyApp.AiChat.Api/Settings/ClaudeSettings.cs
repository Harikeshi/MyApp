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
    public int MaxTokens { get; set; } = 8192;
}