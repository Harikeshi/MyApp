using MyApp.Domain.Notes;

namespace MyApp.Application.Abstractions;

public interface INoteImageRepository
{
    void Add(NoteImage image);

    /// <summary>Картинка по id, только если она принадлежит пользователю.</summary>
    Task<NoteImage?> FindAsync(int id, string userId, CancellationToken ct);

    /// <summary>
    /// После сохранения записи: привязывает к ней картинки из текста, удаляет её картинки, которых в тексте уже нет,
    /// и старые картинки, загруженные, но так и не попавшие ни в одну запись.
    /// </summary>
    Task SyncAsync(string userId, int noteId, IReadOnlyCollection<int> referencedIds, DateTime staleBeforeUtc, CancellationToken ct);
}
