using MyApp.Application.Common;
using MyApp.Application.Todos;
using MyApp.Domain.Todos;

namespace MyApp.Application.Abstractions;

/// <summary>Задача и владелец её проекта (null, если задача без проекта): по ним решается, кто может её менять.</summary>
public record TodoEntry(TodoItem Todo, string? ProjectOwnerId);

/// <summary>
/// Порт хранилища задач. Пользователь видит задачу, если он её автор, исполнитель
/// или владелец/ответственный проекта, в который она входит.
/// </summary>
public interface ITodoRepository
{
    /// <summary>Страница видимых задач (все или одного проекта): незавершённые, по приоритету, по сроку.</summary>
    Task<PagedResult<TodoEntry>> ListAsync(string userId, int? projectId, PageRequest paging, CancellationToken ct);

    /// <summary>Задача по id (с отслеживанием), только если она видна пользователю.</summary>
    Task<TodoEntry?> FindAsync(int id, string userId, CancellationToken ct);

    /// <summary>Все видимые задачи (не больше take) по проектам и разделам: для дерева.</summary>
    Task<IReadOnlyList<TodoEntry>> ListAllAsync(string userId, bool includeDone, int take, CancellationToken ct);

    /// <summary>Видимые задачи со сроком в диапазоне [fromUtc, toUtc): для календаря.</summary>
    Task<IReadOnlyList<TodoEntry>> ListRangeAsync(string userId, DateTime fromUtc, DateTime toUtc, int take, CancellationToken ct);

    void Add(TodoItem todo);

    void Remove(TodoItem todo);

    /// <param name="todayStartUtc">Начало текущего дня клиента: всё, что раньше, считается просроченным.</param>
    Task<TodoStatsResponse> GetStatsAsync(string userId, DateTime todayStartUtc, CancellationToken ct);
}
