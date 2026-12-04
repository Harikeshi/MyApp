namespace MyApp.AiChatApi.Dtos;

public record AiModelDto(Guid Id, string Name, string? Description);
public record ChatDto(Guid Id, string Title, DateTime CreatedAt, DateTime UpdatedAt, int MessageCount);
public record AttachmentDto(Guid Id, string FileName, string ContentType, long FileSize);
public record ChatMessageDto(
    Guid Id, string Role, string Content, DateTime CreatedAt,
    IReadOnlyList<AttachmentDto>? Attachments = null,
    int? InputTokens = null,
    int? OutputTokens = null,
    DateTime? EditedAt = null,
    bool IsTruncated = false);
