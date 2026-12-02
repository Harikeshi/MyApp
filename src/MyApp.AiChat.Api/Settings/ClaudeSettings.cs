namespace MyApp.AiChatApi.Settings;

public sealed class ClaudeSettings
{
    public const string SectionName = "Claude";
    public string BaseUrl { get; set; } = string.Empty;
    public string ApiKey { get; set; } = string.Empty;
    public string AnthropicVersion { get; set; } = "2023-06-01";
    public int MaxTokens { get; set; } = 8192;
}