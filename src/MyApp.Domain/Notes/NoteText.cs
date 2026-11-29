using System.Text.RegularExpressions;

namespace MyApp.Domain.Notes;

/// <summary>Текст записи без разметки (HTML и Markdown) и картинок: по нему идёт поиск и строится превью списка.</summary>
public static class NoteText
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(2);
    private const RegexOptions Opt = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    private static readonly Regex Scripts = new(@"<(script|style)\b[^>]*>.*?</\1\s*>", Opt | RegexOptions.Singleline, Timeout);
    private static readonly Regex HtmlImages = new(@"<img\b[^>]*>", Opt, Timeout);
    private static readonly Regex Breaks = new(@"<(?:br\s*/?|/p|/div|/li|/h[1-6]|/blockquote)\s*>", Opt, Timeout);
    private static readonly Regex Tags = new(@"<[^>]*>", Opt, Timeout);

    private static readonly Regex MdImages = new(@"!\[[^\]]*\]\([^)]*\)", Opt, Timeout);
    private static readonly Regex MdLinks = new(@"\[([^\]]*)\]\([^)]*\)", Opt, Timeout);
    private static readonly Regex LineMarkers = new(@"^[ \t]*(?:#{1,6}|>+|[-*+]|\d+[.)])[ \t]+", Opt | RegexOptions.Multiline, Timeout);
    private static readonly Regex Emphasis = new(@"[*`~]", Opt, Timeout);
    private static readonly Regex Spaces = new(@"\s+", Opt, Timeout);

    public static string ToPlain(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";

        var t = Scripts.Replace(text, " ");
        t = HtmlImages.Replace(t, " ");            // base64 картинок старых записей не должен попадать в текст
        t = Breaks.Replace(t, "\n");
        t = Tags.Replace(t, "");
        t = System.Net.WebUtility.HtmlDecode(t);

        t = MdImages.Replace(t, " ");
        t = MdLinks.Replace(t, "$1");
        t = LineMarkers.Replace(t, "");
        t = Emphasis.Replace(t, "");
        return Spaces.Replace(t, " ").Trim();
    }
}
