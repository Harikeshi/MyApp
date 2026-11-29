namespace MyApp.Application.Search;

public static class Snippet
{
    private const int Before = 50;
    private const int After = 90;

    /// <summary>Кусок текста вокруг первого вхождения запроса; нет вхождения — начало текста.</summary>
    public static string Around(string text, string query)
    {
        if (text.Length == 0) return "";

        var at = query.Length == 0 ? -1 : text.IndexOf(query, StringComparison.OrdinalIgnoreCase);
        var start = at < 0 ? 0 : Math.Max(0, at - Before);
        var end = Math.Min(text.Length, (at < 0 ? 0 : at + query.Length) + (at < 0 ? Before + After : After));

        return (start > 0 ? "…" : "") + text[start..end] + (end < text.Length ? "…" : "");
    }
}
