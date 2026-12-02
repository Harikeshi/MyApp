namespace MyApp.AiChatApi.Entities;

public class Provider
{
    public short Id { get; set; }
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public ICollection<Model> Models { get; set; } = new List<Model>();
}