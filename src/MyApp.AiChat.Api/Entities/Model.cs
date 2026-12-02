namespace MyApp.AiChatApi.Entities;

public class Model
{
    public Guid Id { get; set; }
    public short ProviderId { get; set; }
    public string Code { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public bool SupportsVision { get; set; }
    public bool SupportsFiles { get; set; }
    public int ContextWindow { get; set; }
    public bool IsActive { get; set; }
    public Provider Provider { get; set; } = null!;
    public ICollection<Chat> Chats { get; set; } = new List<Chat>();
}