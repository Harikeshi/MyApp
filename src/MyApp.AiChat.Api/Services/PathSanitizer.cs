namespace MyApp.AiChatApi.Services;

public static class PathSanitizer
{
    /// <summary>
    /// Приводит путь к безопасному относительному виду "a/b/c.txt".
    /// Возвращает null, если путь опасен (.., диск, управляющие символы) или пуст.
    /// </summary>
    public static string? NormalizeRelative(string? raw, int maxLength = 260)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;

        var clean = new List<string>();
        foreach (var segment in raw.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            var s = segment.Trim();
            if (s.Length == 0 || s == ".") continue;
            if (s == "..") return null;
            if (s.Any(char.IsControl) || s.Contains(':')) return null;
            clean.Add(s);
        }

        if (clean.Count == 0) return null;
        var result = string.Join('/', clean);
        return result.Length <= maxLength ? result : null;
    }

    /// <summary>Только имя файла (без каталогов) для загруженного пользователем файла.</summary>
    public static string SafeFileName(string? raw)
    {
        var normalized = NormalizeRelative(raw);
        var name = normalized?.Split('/').Last() ?? "file";
        return name.Length > 255 ? name[..255] : name;
    }
}
