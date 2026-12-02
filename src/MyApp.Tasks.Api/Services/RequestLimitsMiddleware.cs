using Microsoft.AspNetCore.Http.Features;

namespace MyApp.TasksApi.Services;

/// <summary>Лимит размера тела запроса по адресу: большой только там, где он нужен.</summary>
public sealed class RequestLimitsMiddleware(RequestDelegate next)
{
    private const long Default = 256 * 1024;                 // задачи, проекты, поиск
    private const long NoteText = 12L * 1024 * 1024;         // текст заметки до 10 млн символов
    private const long NoteImage = 5L * 1024 * 1024 + 64 * 1024;

    public Task InvokeAsync(HttpContext ctx)
    {
        var feature = ctx.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (feature is { IsReadOnly: false })
            feature.MaxRequestBodySize = LimitFor(ctx.Request.Path);
        return next(ctx);
    }

    private static long LimitFor(PathString path) =>
        path.StartsWithSegments("/notes/images") ? NoteImage
        : path.StartsWithSegments("/notes") ? NoteText
        : Default;
}
