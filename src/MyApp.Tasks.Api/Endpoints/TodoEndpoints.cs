using MyApp.Application.Todos;
using MyApp.TasksApi.Models;

namespace MyApp.TasksApi.Endpoints;

public static class TodoEndpoints
{
    public static IEndpointRouteBuilder MapTodos(this IEndpointRouteBuilder app)
    {
        var todos = app.MapGroup("/todos").RequireAuthorization().RequireRateLimiting("api");

        // GET /todos?projectId=3&page=1&pageSize=20 -> { items, page, pageSize, totalCount, totalPages }
        // без projectId — все задачи, которые видит пользователь
        todos.MapGet("/", (int? projectId, int? page, int? pageSize, TodoService service, CancellationToken ct) =>
            service.ListAsync(projectId, page, pageSize, ct));

        todos.MapPost("/", async (CreateTodoRequest req, TodoService service, CancellationToken ct) =>
            (await service.CreateAsync(req.Title, req.DueAt, req.Priority, req.AssigneeId, req.ProjectId, req.BranchId, ct))
                .ToResult(created => Results.Created($"/todos/{created.Id}", created)));

        // изменить текст, срок, приоритет, исполнителя (автор задачи или владелец проекта)
        todos.MapPut("/{id:int}", async (int id, UpdateTodoRequest req, TodoService service, CancellationToken ct) =>
            (await service.UpdateAsync(id, req.Title, req.DueAt, req.Priority, req.AssigneeId, req.BranchId, ct))
                .ToResult(todo => Results.Ok(todo)));

        // отметка «выполнено» (любой, кто видит задачу)
        todos.MapPatch("/{id:int}/done", async (int id, SetDoneRequest req, TodoService service, CancellationToken ct) =>
            (await service.SetDoneAsync(id, req.IsDone, ct)).ToResult(todo => Results.Ok(todo)));

        todos.MapDelete("/{id:int}", async (int id, TodoService service, CancellationToken ct) =>
            (await service.DeleteAsync(id, ct)).ToResult(_ => Results.NoContent()));

        // Вкладка «Пользователь»: все видимые задачи (по умолчанию невыполненные), дерево собирает клиент по projectId и branchId.
        // { items: [...], truncated: true, если задач больше предела }
        todos.MapGet("/tree", async (bool? includeDone, TodoService service, CancellationToken ct) =>
        {
            var (items, truncated) = await service.ListTreeAsync(includeDone ?? false, ct);
            return Results.Ok(new { items, truncated });
        });

        // Календарь: задачи со сроком в диапазоне [from, to), не больше 62 дней (ISO 8601)
        todos.MapGet("/calendar", (DateTimeOffset from, DateTimeOffset to, TodoService service, CancellationToken ct) =>
            service.ListRangeAsync(from, to, ct));

        // todayStart — начало текущего дня клиента (ISO 8601, необязательно); всё, что раньше, «просрочено»
        todos.MapGet("/stats", (DateTimeOffset? todayStart, TodoService service, CancellationToken ct) =>
            service.GetStatsAsync(todayStart, ct));

        return app;
    }
}
