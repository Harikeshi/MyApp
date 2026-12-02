namespace MyApp.AiChatApi.Dtos;

/// <summary>multipart/form-data: поле "content" и повторяющееся поле "files".</summary>
public sealed class SendMessageForm
{
    public string? Content { get; set; }
    public List<IFormFile>? Files { get; set; }
}
