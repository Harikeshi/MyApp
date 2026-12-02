using MyApp.AiChatApi.Data;
using MyApp.AiChatApi.Dtos;
using MyApp.AiChatApi.Entities;
using MyApp.AiChatApi.Security;
using MyApp.AiChatApi.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace MyApp.AiChatApi.Controllers;

[ApiController]
[Authorize]
[Route("api/chats")]
public class ChatsController : ControllerBase
{
    private readonly AiChatDbContext _db;
    private readonly IAttachmentStorage _storage;
    private readonly ILogger<ChatsController> _log;

    public ChatsController(AiChatDbContext db, IAttachmentStorage storage, ILogger<ChatsController> log)
    {
        _db = db;
        _storage = storage;
        _log = log;
    }

    [HttpPost]
    public async Task<IActionResult> Create(CreateChatRequest request, CancellationToken cancellationToken)
    {
        if (request.ModelId == Guid.Empty)
        {
            return BadRequest(new
            {
                error = "Не указана модель."
            });
        }

        var title = request.Title?.Trim();

        if (string.IsNullOrWhiteSpace(title))
        {
            return BadRequest(new
            {
                error = "Название чата не должно быть пустым."
            });
        }

        var modelExists = await _db.Models
            .AnyAsync(
                model => model.Id == request.ModelId &&
                         model.IsActive,
                cancellationToken);

        if (!modelExists)
        {
            return BadRequest(new
            {
                error = "Указанная модель не найдена или отключена."
            });
        }

        var now = DateTime.UtcNow;
        var chat = new Chat
        {
            Id = Guid.NewGuid(),
            UserId = User.GetUserId(),   // из токена MyApp, а не из тела запроса
            ModelId = request.ModelId,
            Title = title,
            CreatedAt = now,
            UpdatedAt = now
        };

        _db.Chats.Add(chat);

        await _db.SaveChangesAsync(cancellationToken);

        return CreatedAtAction(nameof(GetById),
            new
            {
                chatId = chat.Id
            },
            new ChatDto(chat.Id, chat.Title, chat.CreatedAt, chat.UpdatedAt, 0));
    }

    [HttpGet("{chatId:guid}")]
    public async Task<IActionResult> GetById(Guid chatId, CancellationToken cancellationToken)
    {
        var userId = User.GetUserId();

        var chat = await _db.Chats
            .AsNoTracking()
            .Where(chat => chat.Id == chatId && chat.UserId == userId)
            .Select(chat => new ChatDto(chat.Id, chat.Title, chat.CreatedAt, chat.UpdatedAt, chat.Messages.Count))
            .FirstOrDefaultAsync(cancellationToken);

        if (chat is null)
        {
            return NotFound(new
            {
                error = "Чат не найден."
            });
        }

        return Ok(chat);
    }

    /// <summary>Удаляет чат со всеми сообщениями и файлами. Чужой чат удалить нельзя: владелец берётся из токена.</summary>
    [HttpDelete("{chatId:guid}")]
    public async Task<IActionResult> Delete(Guid chatId, CancellationToken cancellationToken)
    {
        var userId = User.GetUserId();

        var exists = await _db.Chats.AnyAsync(chat => chat.Id == chatId && chat.UserId == userId, cancellationToken);
        if (!exists)
        {
            return NotFound(new
            {
                error = "Чат не найден."
            });
        }

        // Порядок «вложения → сообщения → чат» не зависит от того, настроено ли каскадное удаление в базе.
        await using var transaction = await _db.Database.BeginTransactionAsync(cancellationToken);
        await _db.MessageAttachments.Where(a => a.Message.ChatId == chatId).ExecuteDeleteAsync(cancellationToken);
        await _db.Messages.Where(m => m.ChatId == chatId).ExecuteDeleteAsync(cancellationToken);
        await _db.Chats.Where(chat => chat.Id == chatId && chat.UserId == userId).ExecuteDeleteAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        // Файлы удаляем после базы: сбой здесь оставит лишние файлы на диске, но не «битые» записи в базе.
        try
        {
            _storage.DeleteChatFiles(chatId);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _log.LogWarning(exception, "Не удалось удалить файлы чата {ChatId}", chatId);
        }

        return NoContent();
    }

    [HttpGet("model/{modelId:guid}")]
    public async Task<IActionResult> GetChats(Guid modelId, CancellationToken cancellationToken)
    {
        var userId = User.GetUserId();

        var chats = await _db.Chats
            .AsNoTracking()
            .Where(x => x.ModelId == modelId && x.UserId == userId)
            .OrderByDescending(x => x.UpdatedAt)
            .Select(x => new ChatDto(x.Id, x.Title, x.CreatedAt, x.UpdatedAt, x.Messages.Count))
            .ToListAsync(cancellationToken);

        return Ok(chats);
    }
}
