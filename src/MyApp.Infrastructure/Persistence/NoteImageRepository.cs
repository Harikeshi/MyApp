using Microsoft.EntityFrameworkCore;
using MyApp.Application.Abstractions;
using MyApp.Domain.Notes;

namespace MyApp.Infrastructure.Persistence;

public class NoteImageRepository(TasksDbContext db) : INoteImageRepository
{
    public void Add(NoteImage image) => db.NoteImages.Add(image);

    public Task<NoteImage?> FindAsync(int id, string userId, CancellationToken ct) =>
        db.NoteImages.AsNoTracking().FirstOrDefaultAsync(i => i.Id == id && i.UserId == userId, ct);

    public async Task SyncAsync(
        string userId, int noteId, IReadOnlyCollection<int> referencedIds, DateTime staleBeforeUtc, CancellationToken ct)
    {
        var referenced = referencedIds.ToList();

        await db.NoteImages
            .Where(i => i.UserId == userId && referenced.Contains(i.Id) && (i.NoteId == null || i.NoteId == noteId))
            .ExecuteUpdateAsync(s => s.SetProperty(i => i.NoteId, noteId), ct);

        await db.NoteImages
            .Where(i => i.UserId == userId && i.NoteId == noteId && !referenced.Contains(i.Id))
            .ExecuteDeleteAsync(ct);

        await db.NoteImages
            .Where(i => i.UserId == userId && i.NoteId == null && i.CreatedAt < staleBeforeUtc)
            .ExecuteDeleteAsync(ct);
    }
}
