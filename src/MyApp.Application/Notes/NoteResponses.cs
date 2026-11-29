using MyApp.Domain.Notes;

namespace MyApp.Application.Notes;

/// <summary>Строка списка записей: без содержимого.</summary>
public record NoteListItem(int Id, string Title, NoteTag Tag, DateTime UpdatedAt, string Preview);

/// <param name="IsMarkdown">false — старая запись с HTML (после первой правки становится Markdown).</param>
public record NoteResponse(
    int Id, string Title, NoteTag Tag, string Content, bool IsMarkdown, DateTime CreatedAt, DateTime UpdatedAt);
