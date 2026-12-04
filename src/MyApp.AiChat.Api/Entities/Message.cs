namespace MyApp.AiChatApi.Entities;

public class Message
{
    public Guid Id { get; set; }
    public Guid ChatId { get; set; }
    public string Role { get; set; } = string.Empty;
    public string? Content { get; set; }
    public DateTime CreatedAt { get; set; }
    /// <summary>Токены запроса, на который это ответ (вся история + вложения). Только у ответов ассистента; null — неизвестно.</summary>
    public int? InputTokens { get; set; }
    /// <summary>Токены самого ответа модели.</summary>
    public int? OutputTokens { get; set; }
    /// <summary>Ответ оборвался по лимиту длины (stop_reason = max_tokens): его можно продолжить кнопкой «Продолжить».</summary>
    public bool IsTruncated { get; set; }
    /// <summary>Когда текст сообщения правили. null — не менялось.</summary>
    public DateTime? EditedAt { get; set; }
    public Chat Chat { get; set; } = null!;
    public ICollection<MessageAttachment> Attachments { get; set; } = new List<MessageAttachment>();
}