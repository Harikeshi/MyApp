using System.Text;
using MyApp.AiChatApi.Data;
using MyApp.AiChatApi.Dtos;
using MyApp.AiChatApi.Entities;
using MyApp.AiChatApi.Security;
using MyApp.AiChatApi.Services;
using MyApp.AiChatApi.Settings;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace MyApp.AiChatApi.Controllers;

[ApiController]
[Authorize]
[Route("api/chats/{chatId:guid}/messages")]
public sealed class MessagesController(
    AiChatDbContext db,
    ILlmProvider llmProvider,
    IOptions<ClaudeSettings> claudeOptions,
    IOptions<StorageSettings> storageOptions,
    IAttachmentStorage storage,
    LlmContentBuilder contentBuilder,
    ILogger<MessagesController> log) : ControllerBase
{
    private readonly ClaudeSettings _claudeSettings = claudeOptions.Value;
    private readonly StorageSettings _storageSettings = storageOptions.Value;

    [HttpGet]
    public async Task<IActionResult> GetMessages(Guid chatId, CancellationToken cancellationToken)
    {
        var userId = User.GetUserId();
        var chatExists = await db.Chats.AnyAsync(chat => chat.Id == chatId && chat.UserId == userId, cancellationToken);
        if (!chatExists)
        {
            return NotFound(new { error = "Чат не найден." });
        }

        var messages = await db.Messages.AsNoTracking().Where(message => message.ChatId == chatId)
            .OrderBy(message => message.CreatedAt).ThenBy(message => message.Id)
            .Select(message => new ChatMessageDto(
                message.Id,
                message.Role,
                message.Content ?? string.Empty,
                message.CreatedAt,
                message.Attachments
                    .OrderBy(a => a.CreatedAt).ThenBy(a => a.FileName)
                    .Select(a => new AttachmentDto(a.Id, a.FileName, a.ContentType, a.FileSize))
                    .ToList(),
                message.InputTokens,
                message.OutputTokens,
                message.EditedAt))
            .ToListAsync(cancellationToken);
        return Ok(messages);
    }

    /// <summary>Меняет текст сообщения (пользователя или ассистента). Файлы сообщения не меняются.</summary>
    [HttpPut("{messageId:guid}")]
    public async Task<IActionResult> Edit(
        Guid chatId, Guid messageId, EditMessageRequest request, CancellationToken cancellationToken)
    {
        var userId = User.GetUserId();
        var message = await db.Messages.Include(m => m.Attachments)
            .FirstOrDefaultAsync(m => m.Id == messageId && m.ChatId == chatId && m.Chat.UserId == userId, cancellationToken);
        if (message is null)
        {
            return NotFound(new { error = "Сообщение не найдено." });
        }

        var content = request.Content?.Trim() ?? string.Empty;
        if (content.Length == 0 && message.Attachments.Count == 0)
        {
            return BadRequest(new { error = "Сообщение не должно быть пустым." });
        }

        if (content != message.Content)
        {
            message.Content = content;
            message.EditedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(cancellationToken);
        }

        return Ok(new ChatMessageDto(
            message.Id, message.Role, message.Content ?? string.Empty, message.CreatedAt,
            ToDtos(message.Attachments), message.InputTokens, message.OutputTokens, message.EditedAt));
    }

    /// <summary>Удаляет одно сообщение вместе с его файлами. Остальная переписка остаётся.</summary>
    [HttpDelete("{messageId:guid}")]
    public async Task<IActionResult> Delete(Guid chatId, Guid messageId, CancellationToken cancellationToken)
    {
        var userId = User.GetUserId();

        var exists = await db.Messages.AnyAsync(
            m => m.Id == messageId && m.ChatId == chatId && m.Chat.UserId == userId, cancellationToken);
        if (!exists)
        {
            return NotFound(new { error = "Сообщение не найдено." });
        }

        var paths = await db.MessageAttachments
            .Where(a => a.MessageId == messageId)
            .Select(a => a.StoragePath)
            .ToListAsync(cancellationToken);

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.MessageAttachments.Where(a => a.MessageId == messageId).ExecuteDeleteAsync(cancellationToken);
        await db.Messages.Where(m => m.Id == messageId && m.ChatId == chatId).ExecuteDeleteAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        // файлы — после базы: сбой оставит лишний файл на диске, но не «битую» запись
        foreach (var path in paths)
        {
            try
            {
                storage.DeleteFile(path);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                log.LogWarning(exception, "Не удалось удалить файл {Path} сообщения {MessageId}", path, messageId);
            }
        }

        return NoContent();
    }

    /// <summary>Обычное текстовое сообщение (как раньше).</summary>
    [HttpPost]
    [Consumes("application/json")]
    public Task<IActionResult> SendMessage(Guid chatId, SendMessageRequest request, CancellationToken cancellationToken) =>
        ProcessAsync(chatId, request.Content, [], cancellationToken);

    /// <summary>Сообщение с файлами и/или ZIP-архивами: multipart/form-data (content + files).</summary>
    [HttpPost]
    [Consumes("multipart/form-data")]
    public Task<IActionResult> SendMessageWithFiles(Guid chatId, [FromForm] SendMessageForm form, CancellationToken cancellationToken) =>
        ProcessAsync(chatId, form.Content, form.Files ?? [], cancellationToken);

    private async Task<IActionResult> ProcessAsync(
        Guid chatId, string? rawContent, IReadOnlyList<IFormFile> files, CancellationToken cancellationToken)
    {
        var content = rawContent?.Trim() ?? string.Empty;
        if (content.Length == 0 && files.Count == 0)
        {
            return BadRequest(new { error = "Сообщение не должно быть пустым." });
        }

        if (files.Count > _storageSettings.MaxFilesPerMessage)
        {
            return BadRequest(new { error = $"Слишком много файлов (максимум {_storageSettings.MaxFilesPerMessage})." });
        }

        foreach (var file in files)
        {
            if (file.Length == 0)
            {
                return BadRequest(new { error = $"Файл «{file.FileName}» пустой." });
            }

            if (file.Length > _storageSettings.MaxFileBytes)
            {
                return BadRequest(new
                {
                    error = $"Файл «{file.FileName}» больше {_storageSettings.MaxFileBytes / 1024 / 1024} МБ."
                });
            }
        }

        var userId = User.GetUserId();
        var chat = await db.Chats.Include(chat => chat.Model).ThenInclude(model => model.Provider)
            .FirstOrDefaultAsync(chat => chat.Id == chatId && chat.UserId == userId, cancellationToken);
        if (chat is null)
        {
            return NotFound(new { error = "Чат не найден." });
        }

        if (!chat.Model.IsActive)
        {
            return BadRequest(new { error = "Выбранная модель отключена." });
        }

        if (!string.Equals(chat.Model.Provider.Code, llmProvider.ProviderCode, StringComparison.OrdinalIgnoreCase))
        {
            return BadRequest(new { error = $"Провайдер '{chat.Model.Provider.Code}' " + "пока не подключён." });
        }

        var now = DateTime.UtcNow;
        var userMessage = new Message
            { Id = Guid.NewGuid(), ChatId = chat.Id, Role = "user", Content = content, CreatedAt = now };

        foreach (var file in files)
        {
            var attachmentId = Guid.NewGuid();
            await using var input = file.OpenReadStream();
            var storagePath = await storage.SaveAsync(chat.Id, attachmentId, input, cancellationToken);

            userMessage.Attachments.Add(new MessageAttachment
            {
                Id = attachmentId,
                MessageId = userMessage.Id,
                FileName = PathSanitizer.SafeFileName(file.FileName),
                ContentType = TrimTo(file.ContentType, 100) ?? "application/octet-stream",
                FileSize = file.Length,
                StoragePath = storagePath,
                CreatedAt = now
            });
        }

        db.Messages.Add(userMessage);
        chat.UpdatedAt = now;
        await db.SaveChangesAsync(cancellationToken);

        try
        {
            var historyMessages = await db.Messages.AsNoTracking().Include(message => message.Attachments)
                .Where(message => message.ChatId == chat.Id)
                .OrderBy(message => message.CreatedAt).ThenBy(message => message.Id)
                .ToListAsync(cancellationToken);

            // API требует, чтобы переписка начиналась с сообщения пользователя: если первое сообщение удалили,
            // ответы ассистента в начале отбрасываем (в самом чате они остаются)
            var firstUser = historyMessages.FindIndex(message => message.Role == "user");
            if (firstUser > 0)
            {
                historyMessages = historyMessages.Skip(firstUser).ToList();
            }

            var history = new List<LlmMessage>(historyMessages.Count);
            foreach (var message in historyMessages)
            {
                history.Add(new LlmMessage(
                    message.Role,
                    await contentBuilder.BuildAsync(message, chat.Model, cancellationToken)));
            }

            var llmRequest = new LlmRequest(chat.Model.Code, _claudeSettings.MaxTokens, history, AllowFileOutput: true);
            var llmResponse = await llmProvider.SendAsync(llmRequest, cancellationToken);

            var generated = llmResponse.Files ?? [];
            var assistantNow = DateTime.UtcNow;
            // шлюз мог не вернуть usage: тогда токены неизвестны (null), а не «0», чтобы статистика не считала пустые запросы
            var hasUsage = llmResponse.InputTokens > 0 || llmResponse.OutputTokens > 0;
            var assistantMessage = new Message
            {
                Id = Guid.NewGuid(),
                ChatId = chat.Id,
                Role = "assistant",
                Content = string.IsNullOrWhiteSpace(llmResponse.Content)
                    ? $"Создано файлов: {generated.Count}."
                    : llmResponse.Content,
                CreatedAt = assistantNow,
                InputTokens = hasUsage ? llmResponse.InputTokens : null,
                OutputTokens = hasUsage ? llmResponse.OutputTokens : null
            };

            foreach (var file in generated.Take(_storageSettings.MaxGeneratedFiles))
            {
                // Путь приходит от модели — считаем его недоверенным.
                var relativePath = PathSanitizer.NormalizeRelative(file.Path);
                if (relativePath is null) continue;

                var bytes = Encoding.UTF8.GetBytes(file.Content);
                if (bytes.Length == 0 || bytes.Length > _storageSettings.MaxFileBytes) continue;

                var attachmentId = Guid.NewGuid();
                var storagePath = await storage.SaveAsync(chat.Id, attachmentId, bytes, cancellationToken);
                assistantMessage.Attachments.Add(new MessageAttachment
                {
                    Id = attachmentId,
                    MessageId = assistantMessage.Id,
                    FileName = relativePath,
                    ContentType = "text/plain; charset=utf-8",
                    FileSize = bytes.Length,
                    StoragePath = storagePath,
                    CreatedAt = assistantNow
                });
            }

            db.Messages.Add(assistantMessage);
            chat.UpdatedAt = assistantNow;
            await db.SaveChangesAsync(cancellationToken);

            return Ok(new
            {
                userMessage = new
                {
                    userMessage.Id, userMessage.Role, userMessage.Content, userMessage.CreatedAt,
                    attachments = ToDtos(userMessage.Attachments)
                },
                assistantMessage = new
                {
                    assistantMessage.Id, assistantMessage.Role, assistantMessage.Content, assistantMessage.CreatedAt,
                    assistantMessage.InputTokens, assistantMessage.OutputTokens,
                    attachments = ToDtos(assistantMessage.Attachments)
                },
                usage = new { llmResponse.InputTokens, llmResponse.OutputTokens }
            });
        }
        catch (HttpRequestException exception)
        {
            // Текст ошибки провайдера (в нём бывает ответ шлюза целиком) пишется в журнал, а не отдаётся браузеру.
            log.LogError(exception, "Ошибка AI-провайдера в чате {ChatId}", chatId);
            return StatusCode(StatusCodes.Status502BadGateway,
                new { error = "Ошибка при обращении к AI-провайдеру.", userMessageSaved = true });
        }
        catch (TaskCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            // сработал таймаут HttpClient (10 минут), а не отмена запроса пользователем
            log.LogError(exception, "AI-провайдер не ответил вовремя в чате {ChatId}", chatId);
            return StatusCode(StatusCodes.Status504GatewayTimeout,
                new { error = "AI-провайдер не ответил вовремя.", userMessageSaved = true });
        }
        catch (InvalidOperationException exception)
        {
            log.LogError(exception, "Не удалось получить ответ модели в чате {ChatId}", chatId);
            return StatusCode(StatusCodes.Status500InternalServerError,
                new { error = exception.Message, userMessageSaved = true });
        }
    }

    private static AttachmentDto[] ToDtos(IEnumerable<MessageAttachment> attachments) =>
        attachments
            .OrderBy(a => a.CreatedAt).ThenBy(a => a.FileName, StringComparer.Ordinal)
            .Select(a => new AttachmentDto(a.Id, a.FileName, a.ContentType, a.FileSize))
            .ToArray();

    private static string? TrimTo(string? value, int max) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Length > max ? value[..max] : value;
}
