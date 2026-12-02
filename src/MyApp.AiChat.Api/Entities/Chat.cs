namespace MyApp.AiChatApi.Entities;

public class Chat
{
    public Guid Id { get; set; }
    /// <summary>Id пользователя MyApp (AspNetUsers.Id). Отдельная база, поэтому внешнего ключа нет.</summary>
    public string UserId { get; set; } = string.Empty;
    public Guid ModelId { get; set; }
    public string Title { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public Model Model { get; set; } = null!;
    public ICollection<Message> Messages { get; set; } = new List<Message>();
}