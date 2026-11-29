using Microsoft.EntityFrameworkCore;
using MyApp.Application.Abstractions;
using MyApp.Domain.Todos;

namespace MyApp.Infrastructure.Persistence;

public class ProjectRepository(TasksDbContext db) : IProjectRepository
{
    public async Task<IReadOnlyList<Project>> ListVisibleAsync(string userId, CancellationToken ct) =>
        await db.Projects.AsNoTracking()
            .Include(p => p.Members)
            .Include(p => p.Branches)
            .AsSplitQuery()                 // две коллекции: отдельными запросами, без перемножения строк
            .VisibleTo(userId)
            .OrderBy(p => p.Name)
            .ThenBy(p => p.Id)
            .ToListAsync(ct);

    public Task<Project?> FindVisibleAsync(int id, string userId, CancellationToken ct) =>
        db.Projects
            .Include(p => p.Members)
            .Include(p => p.Branches)
            .AsSplitQuery()
            .VisibleTo(userId)
            .FirstOrDefaultAsync(p => p.Id == id, ct);

    public void Add(Project project) => db.Projects.Add(project);

    public void Remove(Project project) => db.Projects.Remove(project);
}
