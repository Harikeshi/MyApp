using System.IO.Compression;
using MyApp.AiChatApi.Data;
using MyApp.AiChatApi.Security;
using MyApp.AiChatApi.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace MyApp.AiChatApi.Controllers;

[ApiController]
[Authorize]
[Route("api/chats/{chatId:guid}")]
public sealed class AttachmentsController(AiChatDbContext db, IAttachmentStorage storage) : ControllerBase
{
    /// <summary>Скачать один файл (загруженный пользователем или созданный моделью).</summary>
    [HttpGet("attachments/{attachmentId:guid}")]
    public async Task<IActionResult> Download(Guid chatId, Guid attachmentId, CancellationToken cancellationToken)
    {
        var userId = User.GetUserId();
        var attachment = await db.MessageAttachments.AsNoTracking()
            .Where(a => a.Id == attachmentId && a.Message.ChatId == chatId && a.Message.Chat.UserId == userId)
            .FirstOrDefaultAsync(cancellationToken);

        if (attachment is null)
        {
            return NotFound(new { error = "Файл не найден." });
        }

        // Всегда octet-stream + attachment: содержимое не должно исполняться в браузере.
        Response.Headers.XContentTypeOptions = "nosniff";
        return File(storage.OpenRead(attachment.StoragePath), "application/octet-stream", attachment.FileName);
    }

    /// <summary>Скачать все файлы сообщения одним ZIP-архивом (например, всё, что создала модель).</summary>
    [HttpGet("messages/{messageId:guid}/attachments.zip")]
    public async Task<IActionResult> DownloadMessageZip(Guid chatId, Guid messageId, CancellationToken cancellationToken)
    {
        var userId = User.GetUserId();
        var attachments = await db.MessageAttachments.AsNoTracking()
            .Where(a => a.MessageId == messageId && a.Message.ChatId == chatId && a.Message.Chat.UserId == userId)
            .OrderBy(a => a.FileName)
            .ToListAsync(cancellationToken);

        if (attachments.Count == 0)
        {
            return NotFound(new { error = "Файлы не найдены." });
        }

        var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var attachment in attachments)
            {
                var name = UniqueName(PathSanitizer.NormalizeRelative(attachment.FileName) ?? attachment.Id.ToString("N"), usedNames);
                var entry = archive.CreateEntry(name, CompressionLevel.Optimal);

                await using var entryStream = entry.Open();
                await using var source = storage.OpenRead(attachment.StoragePath);
                await source.CopyToAsync(entryStream, cancellationToken);
            }
        }

        buffer.Position = 0;
        Response.Headers.XContentTypeOptions = "nosniff";
        return File(buffer, "application/zip", $"files-{messageId:N}.zip");
    }

    private static string UniqueName(string name, HashSet<string> used)
    {
        if (used.Add(name)) return name;

        var directory = Path.GetDirectoryName(name)?.Replace('\\', '/');
        var stem = Path.GetFileNameWithoutExtension(name);
        var extension = Path.GetExtension(name);
        for (var i = 2; ; i++)
        {
            var file = $"{stem} ({i}){extension}";
            var candidate = string.IsNullOrEmpty(directory) ? file : $"{directory}/{file}";
            if (used.Add(candidate)) return candidate;
        }
    }
}
