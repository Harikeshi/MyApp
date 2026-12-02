using MyApp.Application.Notes;
using MyApp.Domain.Notes;
using MyApp.TasksApi.Models;

namespace MyApp.TasksApi.Endpoints;

public static class NoteEndpoints
{
    public static IEndpointRouteBuilder MapNotes(this IEndpointRouteBuilder app)
    {
        var notes = app.MapGroup("/notes").RequireAuthorization().RequireRateLimiting("api");

        // список без содержимого: [{ id, title, tag, updatedAt, preview }]
        notes.MapGet("/", (NoteService service, CancellationToken ct) => service.ListAsync(ct));

        notes.MapGet("/{id:int}", async (int id, NoteService service, CancellationToken ct) =>
            await service.GetAsync(id, ct) is { } note ? Results.Ok(note) : Results.NotFound());

        notes.MapPost("/", async (NoteRequest req, NoteService service, CancellationToken ct) =>
        {
            var created = await service.CreateAsync(req.Title, req.Tag, req.Content, ct);
            return Results.Created($"/notes/{created.Id}", created);
        });

        notes.MapPut("/{id:int}", async (int id, NoteRequest req, NoteService service, CancellationToken ct) =>
            await service.UpdateAsync(id, req.Title, req.Tag, req.Content, ct) is { } note
                ? Results.Ok(note)
                : Results.NotFound());

        notes.MapDelete("/{id:int}", async (int id, NoteService service, CancellationToken ct) =>
            await service.DeleteAsync(id, ct) ? Results.NoContent() : Results.NotFound());

        // Картинки записей. Загрузка: тело запроса — сам файл; ответ { id }. В текст идёт ссылкой ![](/notes/images/{id}).
        notes.MapPost("/images", async (HttpRequest request, NoteService service, CancellationToken ct) =>
        {
            if (request.ContentLength is > NoteImage.MaxBytes)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["error"] = ["Картинка слишком большая."] });

            // Content-Length можно не указать: читаем не больше лимита + 1 байт
            using var buffer = new MemoryStream();
            var chunk = new byte[81920];
            int read;
            while ((read = await request.Body.ReadAsync(chunk, ct)) > 0)
            {
                buffer.Write(chunk, 0, read);
                if (buffer.Length > NoteImage.MaxBytes) break;
            }

            return (await service.AddImageAsync(buffer.ToArray(), ct)).ToResult(id => Results.Ok(new { id }));
        }).RequireRateLimiting("upload");

        // картинка отдаётся только автору (нужен токен), тип определён по содержимому
        notes.MapGet("/images/{id:int}", async (int id, HttpContext http, NoteService service, CancellationToken ct) =>
        {
            var image = await service.GetImageAsync(id, ct);
            if (image is null) return Results.NotFound();

            http.Response.Headers["X-Content-Type-Options"] = "nosniff";
            http.Response.Headers.CacheControl = "private, max-age=31536000, immutable";   // содержимое картинки не меняется
            return Results.File(image.Data, image.ContentType);
        });

        return app;
    }
}
