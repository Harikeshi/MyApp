namespace MyApp.AiChatApi.Dtos;

public class CreateChatRequest
{
    public Guid ModelId { get; set; }
    public string Title { get; set; } = string.Empty;
}
