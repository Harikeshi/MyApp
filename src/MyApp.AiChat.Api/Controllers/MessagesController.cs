using System.Text;
using System.Text.RegularExpressions;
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
    GenerationTracker tracker,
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
                message.EditedAt,
                message.IsTruncated))
            .ToListAsync(cancellationToken);
        return Ok(messages);
    }

    /// <summary>
    /// Что сейчас происходит в чате: идёт ли ответ модели, сколько он уже длится, сколько токенов получено,
    /// какой файл пишется. Браузер опрашивает этот адрес раз в секунду-две, пока ждёт ответ.
    /// </summary>
    [HttpGet("status")]
    public IActionResult Status(Guid chatId) =>
        Ok(tracker.Snapshot(chatId, User.GetUserId()) ?? GenerationSnapshot.Idle);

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

        return Ok(ToMessageDto(message));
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

        if (ModelProblem(chat) is { } modelProblem)
        {
            return modelProblem;
        }

        // Один ответ за раз: повторная отправка, пока модель ещё пишет, не запускает вторую платную генерацию.
        using var generation = tracker.TryBegin(chatId, userId);
        if (generation is null)
        {
            return Conflict(new { error = "Ассистент ещё отвечает в этом чате. Дождитесь ответа." });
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

        // Дальше работаем без привязки к соединению браузера: если оно оборвётся (прокси, мобильная сеть, закрытая
        // вкладка), ответ всё равно будет получен и сохранён, а не потеряется вместе с оплаченными токенами.
        var work = CancellationToken.None;

        return await GuardProviderAsync(chatId, async () =>
        {
            var llmRequest = await BuildRequestAsync(chat, continuationPrompt: null, generation, work);
            var llmResponse = await llmProvider.SendAsync(llmRequest, work);

            var assistantNow = DateTime.UtcNow;
            // шлюз мог не вернуть usage: тогда токены неизвестны (null), а не «0», чтобы статистика не считала пустые запросы
            var hasUsage = llmResponse.InputTokens > 0 || llmResponse.OutputTokens > 0;
            var assistantMessage = new Message
            {
                Id = Guid.NewGuid(),
                ChatId = chat.Id,
                Role = "assistant",
                Content = AssistantText(llmResponse),
                CreatedAt = assistantNow,
                InputTokens = hasUsage ? llmResponse.InputTokens : null,
                OutputTokens = hasUsage ? llmResponse.OutputTokens : null,
                IsTruncated = llmResponse.Truncated
            };

            var saved = await SaveGeneratedFilesAsync(
                assistantMessage.Id, chat.Id, llmResponse.Files ?? [], [], assistantNow, work);
            foreach (var attachment in saved.Added)
            {
                assistantMessage.Attachments.Add(attachment);
            }

            db.Messages.Add(assistantMessage);
            chat.UpdatedAt = assistantNow;
            await db.SaveChangesAsync(work);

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
                    assistantMessage.InputTokens, assistantMessage.OutputTokens, assistantMessage.IsTruncated,
                    attachments = ToDtos(assistantMessage.Attachments)
                },
                usage = new { llmResponse.InputTokens, llmResponse.OutputTokens }
            });
        }, userMessageSaved: true, work);
    }

    /// <summary>Что просим у модели, когда её ответ оборвался по лимиту длины.</summary>
    private const string ContinuePrompt =
        "Твой предыдущий ответ оборвался из-за лимита длины. Продолжи его ровно с того места, где он закончился: " +
        "не повторяй уже написанное, не добавляй вступлений и слов о продолжении. Если оборвалось на середине слова " +
        "или предложения, начни с недостающей части. Если был открыт блок кода, продолжай внутри него, не открывай новый. " +
        "Файлы, которые уже созданы и показаны выше, повторно не отправляй; недостающие создай через create_files, " +
        "по одному файлу умеренного размера, чтобы снова не упереться в лимит.";

    private static string BuildContinuePrompt(IReadOnlyCollection<string> incompleteFiles) =>
        incompleteFiles.Count == 0
            ? ContinuePrompt
            : ContinuePrompt + " Оборван файл: " + string.Join(", ", incompleteFiles.Select(name => $"«{name}»")) +
              ". Допиши его через create_files с append=true: тот же path, в content только недостающее продолжение, " +
              "начиная ровно с места обрыва (не с начала файла).";

    /// <summary>
    /// Продолжает ответ ассистента, оборванный по лимиту длины. Продолжение дописывается в то же сообщение
    /// (текст и новые файлы), токены суммируются. Продолжить можно только последнее сообщение чата.
    /// </summary>
    [HttpPost("{messageId:guid}/continue")]
    public async Task<IActionResult> Continue(Guid chatId, Guid messageId, CancellationToken cancellationToken)
    {
        var userId = User.GetUserId();
        var chat = await db.Chats.Include(c => c.Model).ThenInclude(model => model.Provider)
            .FirstOrDefaultAsync(c => c.Id == chatId && c.UserId == userId, cancellationToken);
        if (chat is null)
        {
            return NotFound(new { error = "Чат не найден." });
        }

        var message = await db.Messages.Include(m => m.Attachments)
            .FirstOrDefaultAsync(m => m.Id == messageId && m.ChatId == chatId, cancellationToken);
        if (message is null)
        {
            return NotFound(new { error = "Сообщение не найдено." });
        }

        if (message.Role != "assistant" || !message.IsTruncated)
        {
            return Conflict(new { error = "Этот ответ не оборван." });
        }

        // тот же порядок, что и у истории: по времени, затем по id
        var lastId = await db.Messages.AsNoTracking().Where(m => m.ChatId == chatId)
            .OrderByDescending(m => m.CreatedAt).ThenByDescending(m => m.Id)
            .Select(m => m.Id).FirstAsync(cancellationToken);
        if (lastId != messageId)
        {
            return Conflict(new { error = "Продолжить можно только последний ответ в чате." });
        }

        if (ModelProblem(chat) is { } modelProblem)
        {
            return modelProblem;
        }

        using var generation = tracker.TryBegin(chatId, userId);
        if (generation is null)
        {
            return Conflict(new { error = "Ассистент ещё отвечает в этом чате. Дождитесь ответа." });
        }

        var work = CancellationToken.None;   // см. ProcessAsync: ответ не должен теряться вместе с соединением
        var incompleteFiles = message.Attachments
            .Where(a => AttachmentKinds.IsIncomplete(a.ContentType)).Select(a => a.FileName).ToList();

        return await GuardProviderAsync(chatId, async () =>
        {
            var llmRequest = await BuildRequestAsync(chat, BuildContinuePrompt(incompleteFiles), generation, work);
            var llmResponse = await llmProvider.SendAsync(llmRequest, work);

            var now = DateTime.UtcNow;
            message.Content = JoinContinuation(RealText(message.Content), llmResponse.Content);
            message.IsTruncated = llmResponse.Truncated;
            if (llmResponse.InputTokens > 0 || llmResponse.OutputTokens > 0)
            {
                message.InputTokens = (message.InputTokens ?? 0) + llmResponse.InputTokens;
                message.OutputTokens = (message.OutputTokens ?? 0) + llmResponse.OutputTokens;
            }

            var saved = await SaveGeneratedFilesAsync(
                message.Id, chat.Id, llmResponse.Files ?? [], message.Attachments.ToList(), now, work);

            // Add явно: у вложений ключ задан заранее, и без Add EF принял бы их за уже существующие (UPDATE вместо INSERT)
            foreach (var attachment in saved.Added)
            {
                db.MessageAttachments.Add(attachment);
                message.Attachments.Add(attachment);
            }

            // оборванный файл заменён дописанным (или созданным заново): старая запись и файл на диске не нужны
            foreach (var old in saved.Replaced)
            {
                message.Attachments.Remove(old);
                db.MessageAttachments.Remove(old);
            }

            chat.UpdatedAt = now;
            await db.SaveChangesAsync(work);

            foreach (var old in saved.Replaced)
            {
                try
                {
                    storage.DeleteFile(old.StoragePath);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    log.LogWarning(exception, "Не удалось удалить старый файл {Path} сообщения {MessageId}", old.StoragePath, message.Id);
                }
            }

            return Ok(ToMessageDto(message));
        }, userMessageSaved: false, work);
    }

    /// <summary>Переписка чата для модели (+ необязательная служебная просьба в конце, в базе она не хранится).</summary>
    private async Task<LlmRequest> BuildRequestAsync(
        Chat chat, string? continuationPrompt, IProgress<LlmProgress>? progress, CancellationToken cancellationToken)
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

        // Старые версии файлов ассистента (тот же путь создан заново в более новом ответе) в запрос не берём:
        // они только раздувают контекст, а каждый токен контекста оплачивается при каждом сообщении.
        var staleFiles = new HashSet<Guid>();
        var newerPaths = new HashSet<string>(StringComparer.Ordinal);
        foreach (var assistant in Enumerable.Reverse(historyMessages).Where(m => m.Role == "assistant"))
        {
            foreach (var attachment in assistant.Attachments.Where(a => newerPaths.Contains(a.FileName)))
                staleFiles.Add(attachment.Id);
            foreach (var attachment in assistant.Attachments)
                newerPaths.Add(attachment.FileName);
        }

        var history = new List<LlmMessage>(historyMessages.Count + 1);
        foreach (var message in historyMessages)
        {
            history.Add(new LlmMessage(
                message.Role,
                await contentBuilder.BuildAsync(message, chat.Model, cancellationToken, staleFiles)));
        }

        if (continuationPrompt is not null)
        {
            history.Add(new LlmMessage("user", [new LlmTextPart(continuationPrompt)]));
        }

        return new LlmRequest(chat.Model.Code, _claudeSettings.MaxTokens, history, AllowFileOutput: true, Progress: progress);
    }

    private sealed record SavedFiles(List<MessageAttachment> Added, List<MessageAttachment> Replaced);

    private sealed record PendingFile(string Path, string Content, bool Append, bool Incomplete);

    /// <summary>
    /// Сохраняет файлы, которые вернула модель (пути от модели считаются недоверенными). Файл с append=true дописывается
    /// в конец уже созданного файла того же сообщения (<paramref name="current"/>): так продолжается оборванный файл.
    /// Оборванный файл, созданный заново целиком, тоже заменяет старый. Replaced — записи, которые нужно удалить.
    /// </summary>
    private async Task<SavedFiles> SaveGeneratedFilesAsync(
        Guid messageId, Guid chatId, IReadOnlyList<LlmGeneratedFile> generated,
        IReadOnlyCollection<MessageAttachment> current, DateTime createdAt, CancellationToken cancellationToken)
    {
        var added = new List<MessageAttachment>();
        var replaced = new List<MessageAttachment>();

        // внутри одного ответа «дописать» склеивается с файлом, который уже был в этом же ответе
        var pending = new List<PendingFile>();
        foreach (var file in generated)
        {
            var relativePath = PathSanitizer.NormalizeRelative(file.Path);
            if (relativePath is null) continue;

            var sameResponse = file.Append ? pending.FindIndex(p => p.Path == relativePath) : -1;
            if (sameResponse >= 0)
                pending[sameResponse] = pending[sameResponse] with
                {
                    Content = pending[sameResponse].Content + file.Content,
                    Incomplete = file.Incomplete
                };
            else
                pending.Add(new PendingFile(relativePath, file.Content, file.Append, file.Incomplete));
        }

        foreach (var file in pending.Take(_storageSettings.MaxGeneratedFiles))
        {
            var text = file.Content;
            var previous = current.FirstOrDefault(a =>
                a.FileName == file.Path && !replaced.Contains(a) &&
                (file.Append || AttachmentKinds.IsIncomplete(a.ContentType)));

            if (previous is not null && file.Append)
            {
                var oldBytes = await storage.ReadAllBytesAsync(previous.StoragePath, cancellationToken);
                text = Encoding.UTF8.GetString(oldBytes) + text;
            }

            var bytes = Encoding.UTF8.GetBytes(text);
            if (bytes.Length == 0 || bytes.Length > _storageSettings.MaxFileBytes) continue;

            var attachmentId = Guid.NewGuid();
            var storagePath = await storage.SaveAsync(chatId, attachmentId, bytes, cancellationToken);
            added.Add(new MessageAttachment
            {
                Id = attachmentId,
                MessageId = messageId,
                FileName = file.Path,
                ContentType = file.Incomplete ? AttachmentKinds.IncompleteText : AttachmentKinds.Text,
                FileSize = bytes.Length,
                StoragePath = storagePath,
                CreatedAt = createdAt
            });

            if (previous is not null) replaced.Add(previous);
        }

        return new SavedFiles(added, replaced);
    }

    private IActionResult? ModelProblem(Chat chat)
    {
        if (!chat.Model.IsActive)
        {
            return BadRequest(new { error = "Выбранная модель отключена." });
        }

        if (!string.Equals(chat.Model.Provider.Code, llmProvider.ProviderCode, StringComparison.OrdinalIgnoreCase))
        {
            return BadRequest(new { error = $"Провайдер '{chat.Model.Provider.Code}' " + "пока не подключён." });
        }

        return null;
    }

    /// <summary>Единая обработка сбоев модели: подробности только в журнале, браузеру — короткая причина.</summary>
    private async Task<IActionResult> GuardProviderAsync(
        Guid chatId, Func<Task<IActionResult>> action, bool userMessageSaved, CancellationToken cancellationToken)
    {
        try
        {
            return await action();
        }
        catch (HttpRequestException exception)
        {
            // Текст ошибки провайдера (в нём бывает ответ шлюза целиком) пишется в журнал, а не отдаётся браузеру.
            log.LogError(exception, "Ошибка AI-провайдера в чате {ChatId}", chatId);
            return StatusCode(StatusCodes.Status502BadGateway,
                new { error = "Ошибка при обращении к AI-провайдеру.", userMessageSaved });
        }
        catch (TaskCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            // сработал таймаут HttpClient (10 минут), а не отмена запроса пользователем
            log.LogError(exception, "AI-провайдер не ответил вовремя в чате {ChatId}", chatId);
            return StatusCode(StatusCodes.Status504GatewayTimeout,
                new { error = "AI-провайдер не ответил вовремя.", userMessageSaved });
        }
        catch (InvalidOperationException exception)
        {
            log.LogError(exception, "Не удалось получить ответ модели в чате {ChatId}", chatId);
            return StatusCode(StatusCodes.Status500InternalServerError,
                new { error = exception.Message, userMessageSaved });
        }
    }

    // «Создано файлов: N.» подставляется, когда модель вернула только файлы; это не текст ответа
    private static readonly Regex FilesPlaceholder = new(@"^Создано файлов: \d+\.$", RegexOptions.Compiled);

    private static string RealText(string? content) =>
        content is null || FilesPlaceholder.IsMatch(content.Trim()) ? string.Empty : content;

    private static string AssistantText(LlmResponse response)
    {
        if (!string.IsNullOrWhiteSpace(response.Content)) return response.Content;
        var files = response.Files?.Count ?? 0;
        // оборванный ответ без текста остаётся пустым: продолжение допишется в это же сообщение
        return files > 0 ? $"Создано файлов: {files}." : string.Empty;
    }

    /// <summary>
    /// Склеивает оборванный текст с продолжением. На середине слова или строки дописываем встык; если оборвалось
    /// сразу после конца предложения или строки кода, ставим перевод строки (в Markdown одиночный перевод — это пробел).
    /// </summary>
    internal static string JoinContinuation(string previous, string? next)
    {
        next ??= string.Empty;
        if (previous.Length == 0) return next;
        if (next.Length == 0) return previous;

        var lastChar = previous[^1];
        var needsBreak = !char.IsWhiteSpace(lastChar) && !char.IsWhiteSpace(next[0]) && ".!?:;{}".Contains(lastChar);
        return needsBreak ? previous + "\n" + next : previous + next;
    }

    private static ChatMessageDto ToMessageDto(Message message) => new(
        message.Id, message.Role, message.Content ?? string.Empty, message.CreatedAt,
        ToDtos(message.Attachments), message.InputTokens, message.OutputTokens, message.EditedAt, message.IsTruncated);

    private static AttachmentDto[] ToDtos(IEnumerable<MessageAttachment> attachments) =>
        attachments
            .OrderBy(a => a.CreatedAt).ThenBy(a => a.FileName, StringComparer.Ordinal)
            .Select(a => new AttachmentDto(a.Id, a.FileName, a.ContentType, a.FileSize))
            .ToArray();

    private static string? TrimTo(string? value, int max) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Length > max ? value[..max] : value;
}
