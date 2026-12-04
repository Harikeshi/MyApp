using System.Text;
using MyApp.AiChatApi.Entities;

namespace MyApp.AiChatApi.Services;

/// <summary>Собирает содержимое сообщения для модели: текст + вложения (изображения, PDF, текстовые файлы, ZIP).</summary>
public sealed class LlmContentBuilder(IAttachmentStorage storage, ZipTextExtractor zipExtractor)
{
    private const long MaxImageBytes = 5 * 1024 * 1024; // лимит Claude API на одно изображение

    private static readonly Dictionary<string, string> ImageTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".png"] = "image/png",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".gif"] = "image/gif",
        [".webp"] = "image/webp"
    };

    /// <param name="staleFiles">
    /// Файлы ассистента, которые позже созданы заново (тот же путь в более новом ответе): старая версия модели не нужна,
    /// в запрос она не попадает (экономит токены). Остаётся только строка с именем.
    /// </param>
    public async Task<IReadOnlyList<LlmPart>> BuildAsync(
        Message message, Model model, CancellationToken ct, ISet<Guid>? staleFiles = null)
    {
        var parts = new List<LlmPart>();
        // Стабильный порядок важен: при prompt caching префикс запроса не должен меняться.
        var attachments = message.Attachments
            .OrderBy(a => a.CreatedAt)
            .ThenBy(a => a.FileName, StringComparer.Ordinal)
            .ToList();

        if (message.Role == "assistant")
        {
            if (!string.IsNullOrWhiteSpace(message.Content))
                parts.Add(new LlmTextPart(message.Content));

            // Файлы, созданные ассистентом, возвращаем в контекст текстом, чтобы модель «помнила» их.
            foreach (var attachment in attachments)
            {
                if (staleFiles is not null && staleFiles.Contains(attachment.Id))
                {
                    parts.Add(new LlmTextPart(
                        $"[Файл, созданный ассистентом: {attachment.FileName} — старая версия, ниже в переписке есть новая; содержимое не передаётся]"));
                    continue;
                }

                var bytes = await storage.ReadAllBytesAsync(attachment.StoragePath, ct);
                var note = AttachmentKinds.IsIncomplete(attachment.ContentType)
                    ? " — ОБОРВАН лимитом длины, конец файла не создан"
                    : string.Empty;
                parts.Add(new LlmTextPart(
                    $"[Файл, созданный ассистентом: {attachment.FileName}{note}]\n{Encoding.UTF8.GetString(bytes)}"));
            }
        }
        else
        {
            foreach (var attachment in attachments)
                parts.AddRange(await BuildAttachmentAsync(attachment, model, ct));

            if (!string.IsNullOrWhiteSpace(message.Content))
                parts.Add(new LlmTextPart(message.Content));
        }

        // API не принимает сообщение без содержимого.
        if (parts.Count == 0)
            parts.Add(new LlmTextPart("(пустое сообщение)"));

        return parts;
    }

    private async Task<List<LlmPart>> BuildAttachmentAsync(MessageAttachment attachment, Model model, CancellationToken ct)
    {
        var extension = Path.GetExtension(attachment.FileName);

        if (ImageTypes.TryGetValue(extension, out var mediaType))
        {
            if (!model.SupportsVision) return Note(attachment, "модель не поддерживает изображения");
            if (attachment.FileSize > MaxImageBytes) return Note(attachment, "изображение больше 5 МБ");

            var bytes = await storage.ReadAllBytesAsync(attachment.StoragePath, ct);
            return [new LlmTextPart($"[Изображение: {attachment.FileName}]"), new LlmImagePart(mediaType, bytes)];
        }

        if (extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase))
        {
            if (!model.SupportsFiles) return Note(attachment, "модель не поддерживает PDF");

            var bytes = await storage.ReadAllBytesAsync(attachment.StoragePath, ct);
            if (bytes.Length < 4 || bytes[0] != '%' || bytes[1] != 'P' || bytes[2] != 'D' || bytes[3] != 'F')
                return Note(attachment, "файл не является PDF");

            return [new LlmTextPart($"[PDF: {attachment.FileName}]"), new LlmPdfPart(bytes)];
        }

        if (extension.Equals(".zip", StringComparison.OrdinalIgnoreCase))
            return await BuildZipAsync(attachment);

        if (ZipTextExtractor.IsTextFile(attachment.FileName))
        {
            var bytes = await storage.ReadAllBytesAsync(attachment.StoragePath, ct);
            if (!ZipTextExtractor.TryDecodeText(bytes, out var text))
                return Note(attachment, "файл не является текстом UTF-8");

            return [new LlmTextPart($"=== {attachment.FileName} ===\n{text}")];
        }

        return Note(attachment, "неподдерживаемый формат");
    }

    private async Task<List<LlmPart>> BuildZipAsync(MessageAttachment attachment)
    {
        ZipExtractionResult result;
        try
        {
            await using var stream = storage.OpenRead(attachment.StoragePath);
            result = zipExtractor.Extract(stream);
        }
        catch (InvalidDataException)
        {
            return Note(attachment, "не удалось прочитать архив");
        }

        var parts = new List<LlmPart>
        {
            new LlmTextPart($"[Архив «{attachment.FileName}»: передано файлов — {result.Files.Count}]")
        };

        foreach (var file in result.Files)
            parts.Add(new LlmTextPart($"=== {file.Path} (из архива {attachment.FileName}) ===\n{file.Text}"));

        if (result.Skipped.Count > 0 || result.Truncated)
        {
            var list = string.Join("\n", result.Skipped.Take(30));
            var more = result.Skipped.Count > 30 ? $"\n…и ещё {result.Skipped.Count - 30}" : string.Empty;
            var trunc = result.Truncated ? "\nАрхив прочитан не полностью (лимиты размера/количества)." : string.Empty;
            parts.Add(new LlmTextPart($"[Не переданы из архива «{attachment.FileName}»:\n{list}{more}{trunc}]"));
        }

        return parts;
    }

    private static List<LlmPart> Note(MessageAttachment attachment, string reason) =>
        [new LlmTextPart($"[Файл «{attachment.FileName}» не передан модели: {reason}]")];
}
