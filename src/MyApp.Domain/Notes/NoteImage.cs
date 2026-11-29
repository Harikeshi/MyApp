namespace MyApp.Domain.Notes;

/// <summary>Картинка записи. Лежит в базе и подключается к тексту ссылкой /notes/images/{id}.</summary>
public class NoteImage
{
    public const int MaxBytes = 5 * 1024 * 1024;

    private NoteImage() { }                     // для EF Core

    public NoteImage(string userId, string contentType, byte[] data, DateTime createdAtUtc)
    {
        UserId = userId;
        ContentType = contentType;
        Data = data;
        CreatedAt = createdAtUtc;
    }

    public int Id { get; private set; }
    public string UserId { get; private set; } = "";

    /// <summary>Запись, в тексте которой есть эта картинка. null — загружена, но запись ещё не сохранена.</summary>
    public int? NoteId { get; private set; }
    public string ContentType { get; private set; } = "";
    public byte[] Data { get; private set; } = [];
    public DateTime CreatedAt { get; private set; }
}
