using System.IO.Compression;
using System.Text;
using MyApp.AiChatApi.Settings;
using Microsoft.Extensions.Options;

namespace MyApp.AiChatApi.Services;

public sealed record ExtractedFile(string Path, string Text);

public sealed record ZipExtractionResult(
    IReadOnlyList<ExtractedFile> Files,
    IReadOnlyList<string> Skipped,
    bool Truncated);

/// <summary>
/// Читает текстовые файлы из ZIP в память. На диск ничего не пишется (zip-slip невозможен),
/// объём чтения ограничен (zip-бомбы).
/// </summary>
public sealed class ZipTextExtractor(IOptions<StorageSettings> options)
{
    private static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".cs", ".csproj", ".sln", ".slnx", ".props", ".targets", ".razor", ".cshtml",
        ".json", ".xml", ".yml", ".yaml", ".toml", ".ini", ".config", ".env",
        ".md", ".txt", ".csv", ".sql", ".sh", ".ps1",
        ".html", ".css", ".scss", ".js", ".ts", ".tsx", ".jsx",
        ".py", ".cpp", ".cc", ".c", ".h", ".hpp", ".cmake", ".go", ".rs", ".java", ".kt"
    };

    private static readonly HashSet<string> TextNames = new(StringComparer.OrdinalIgnoreCase)
        { "Dockerfile", "Makefile", ".gitignore", ".editorconfig", "LICENSE" };

    private static readonly HashSet<string> ExcludedDirs = new(StringComparer.OrdinalIgnoreCase)
        { ".git", "bin", "obj", "node_modules", ".vs", ".idea", "packages" };

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static bool IsTextFile(string fileName) =>
        TextExtensions.Contains(Path.GetExtension(fileName)) || TextNames.Contains(Path.GetFileName(fileName));

    public static bool TryDecodeText(byte[] bytes, out string text)
    {
        text = string.Empty;
        if (Array.IndexOf(bytes, (byte)0) >= 0) return false;
        try
        {
            text = StrictUtf8.GetString(bytes).TrimStart('\uFEFF');
            return true;
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }

    /// <exception cref="InvalidDataException">Файл не является корректным ZIP.</exception>
    public ZipExtractionResult Extract(Stream zipStream)
    {
        var limits = options.Value;
        var files = new List<ExtractedFile>();
        var skipped = new List<string>();
        long totalAccepted = 0;
        long totalRead = 0;
        var readBudget = limits.ZipMaxTotalTextBytes * 4; // общий потолок работы декомпрессии
        var truncated = false;
        var scanned = 0;

        using var archive = new ZipArchive(zipStream, ZipArchiveMode.Read, leaveOpen: true);

        foreach (var entry in archive.Entries)
        {
            if (++scanned > limits.ZipMaxEntries) { truncated = true; break; }
            if (string.IsNullOrEmpty(entry.Name)) continue; // каталог

            var path = PathSanitizer.NormalizeRelative(entry.FullName);
            if (path is null) { skipped.Add($"{entry.FullName} (небезопасный путь)"); continue; }

            var segments = path.Split('/');
            if (segments[..^1].Any(ExcludedDirs.Contains)) continue;

            if (!IsTextFile(path)) { skipped.Add($"{path} (формат не поддерживается)"); continue; }

            if (totalRead >= readBudget) { truncated = true; break; }

            var bytes = ReadLimited(entry, limits.ZipMaxEntryBytes, ref totalRead, out var exceeded);
            if (exceeded) { skipped.Add($"{path} (больше {limits.ZipMaxEntryBytes / 1024} КБ)"); continue; }

            if (totalAccepted + bytes.Length > limits.ZipMaxTotalTextBytes)
            {
                truncated = true;
                skipped.Add($"{path} (превышен общий лимит объёма)");
                continue;
            }

            if (!TryDecodeText(bytes, out var text)) { skipped.Add($"{path} (не текст UTF-8)"); continue; }

            totalAccepted += bytes.Length;
            files.Add(new ExtractedFile(path, text));
        }

        return new ZipExtractionResult(files, skipped, truncated);
    }

    private static byte[] ReadLimited(ZipArchiveEntry entry, long max, ref long totalRead, out bool exceeded)
    {
        using var stream = entry.Open();
        using var ms = new MemoryStream();
        var buffer = new byte[16 * 1024];
        long read = 0;
        int n;

        // Не доверяем entry.Length из заголовка: читаем с жёстким ограничением.
        while ((n = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            read += n;
            totalRead += n;
            if (read > max) { exceeded = true; return []; }
            ms.Write(buffer, 0, n);
        }

        exceeded = false;
        return ms.ToArray();
    }
}
