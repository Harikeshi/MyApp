using Microsoft.EntityFrameworkCore;
using MyApp.Application.Abstractions;

namespace MyApp.Infrastructure.Persistence;

/// <summary>
/// Удаляет данные пользователя в модуле «Задачи». Выполняется до удаления аккаунта (см. /account/delete).
/// Все шаги в одной транзакции и повторяемы.
/// </summary>
public sealed class TasksDataPurger(TasksDbContext db) : IUserDataPurger
{
    public string Module => ModuleSchemas.Tasks;

    public async Task PurgeAsync(string userId, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);

        // задачи других людей, назначенные на пользователя: остаются, но без исполнителя
        await db.Todos.Where(t => t.AssigneeId == userId)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.AssigneeId, (string?)null), ct);

        // участие в чужих проектах
        await db.ProjectMembers.Where(m => m.UserId == userId).ExecuteDeleteAsync(ct);

        // свои проекты; их задачи и участников база удаляет каскадом (внутри модуля внешние ключи остались)
        await db.Projects.Where(p => p.OwnerId == userId).ExecuteDeleteAsync(ct);

        await db.Todos.Where(t => t.UserId == userId).ExecuteDeleteAsync(ct);
        await db.Notes.Where(n => n.UserId == userId).ExecuteDeleteAsync(ct);        // картинки записей каскадом
        await db.NoteImages.Where(i => i.UserId == userId).ExecuteDeleteAsync(ct);   // загруженные, но не привязанные к записи

        await transaction.CommitAsync(ct);
    }
}

/// <summary>Удаляет данные пользователя в модуле «Новости»: комментарии и жалобы.</summary>
public sealed class NewsDataPurger(NewsDbContext db) : IUserDataPurger
{
    public string Module => ModuleSchemas.News;

    public async Task PurgeAsync(string userId, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);

        await db.NewsCommentReports.Where(r => r.UserId == userId).ExecuteDeleteAsync(ct);
        await db.NewsComments.Where(c => c.UserId == userId).ExecuteDeleteAsync(ct);   // жалобы на них удаляются каскадом

        await transaction.CommitAsync(ct);
    }
}
