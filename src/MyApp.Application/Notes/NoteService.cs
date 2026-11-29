using System.Text.RegularExpressions;
using MyApp.Application.Abstractions;
using MyApp.Application.Common;
using MyApp.Domain.Notes;

namespace MyApp.Application.Notes;

/// <summary>Записи видны и доступны только их автору: чужая запись для пользователя «не найдена».</summary>
public class NoteService(
    INoteRepository notes,
    INoteImageRepository images,
    ITasksUnitOfWork unitOfWork,
    ICurrentUser user,
    TimeProvider clock)
{
    public const int MaxListed = 1000;
    private const int MaxImageRefs = 200;
    private static readonly TimeSpan StaleImageAge = TimeSpan.FromDays(1);

    // ссылки на картинки в тексте: ![](/notes/images/12)
    private static readonly Regex ImageRef = new(@"/notes/images/(\d{1,9})", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));

    public Task<IReadOnlyList<NoteListItem>> ListAsync(CancellationToken ct) =>
        notes.ListAsync(user.Id, MaxListed, ct);

    public async Task<NoteResponse?> GetAsync(int id, CancellationToken ct)
    {
        var note = await notes.FindAsync(id, user.Id, ct);
        return note is null ? null : ToResponse(note);
    }

    public async Task<NoteResponse> CreateAsync(string title, NoteTag tag, string content, CancellationToken ct)
    {
        var note = new Note(user.Id, title, tag, content, clock.GetUtcNow().UtcDateTime);

        notes.Add(note);
        await unitOfWork.SaveChangesAsync(ct);
        await SyncImagesAsync(note, ct);
        return ToResponse(note);
    }

    public async Task<NoteResponse?> UpdateAsync(int id, string title, NoteTag tag, string content, CancellationToken ct)
    {
        var note = await notes.FindAsync(id, user.Id, ct);
        if (note is null) return null;

        note.Update(title, tag, content, clock.GetUtcNow().UtcDateTime);
        await unitOfWork.SaveChangesAsync(ct);
        await SyncImagesAsync(note, ct);
        return ToResponse(note);
    }

    /// <summary>Картинки записи удаляет база вместе с ней (внешний ключ NoteImages.NoteId ... ON DELETE CASCADE).</summary>
    public async Task<bool> DeleteAsync(int id, CancellationToken ct)
    {
        var note = await notes.FindAsync(id, user.Id, ct);
        if (note is null) return false;

        notes.Remove(note);
        await unitOfWork.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>Сохраняет картинку и возвращает её id; в текст записи она попадает ссылкой /notes/images/{id}.</summary>
    public async Task<Outcome<int>> AddImageAsync(byte[] data, CancellationToken ct)
    {
        if (data.Length == 0) return Outcome<int>.Invalid("Пустой файл.");
        if (data.Length > NoteImage.MaxBytes)
            return Outcome<int>.Invalid($"Картинка больше {NoteImage.MaxBytes / 1024 / 1024} МБ.");

        var type = ImageSniffer.Detect(data);
        if (type is null) return Outcome<int>.Invalid("Это не картинка (допустимы jpeg, png, gif, webp).");

        var image = new NoteImage(user.Id, type, data, clock.GetUtcNow().UtcDateTime);
        images.Add(image);
        await unitOfWork.SaveChangesAsync(ct);
        return Outcome<int>.Ok(image.Id);
    }

    public Task<NoteImage?> GetImageAsync(int id, CancellationToken ct) => images.FindAsync(id, user.Id, ct);

    private async Task SyncImagesAsync(Note note, CancellationToken ct)
    {
        var ids = ImageRef.Matches(note.Content)
            .Select(m => int.Parse(m.Groups[1].Value))
            .Distinct()
            .Take(MaxImageRefs)
            .ToList();
        await images.SyncAsync(user.Id, note.Id, ids, clock.GetUtcNow().UtcDateTime - StaleImageAge, ct);
    }

    private static NoteResponse ToResponse(Note n) =>
        new(n.Id, n.Title, n.Tag, n.Content, n.IsMarkdown, n.CreatedAt, n.UpdatedAt);
}
