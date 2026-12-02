using Microsoft.EntityFrameworkCore;
using MyApp.AiChatApi.Data;

namespace MyApp.AiChatApi.Services;

/// <summary>Удаляет все чаты, сообщения и файлы пользователя (удаление аккаунта в MyApp). Повтор безопасен.</summary>
public sealed class ChatDataPurger(AiChatDbContext db, IAttachmentStorage storage, ILogger<ChatDataPurger> log)
{
    public async Task PurgeAsync(string userId, CancellationToken ct)
    {
        var chatIds = await db.Chats.Where(chat => chat.UserId == userId).Select(chat => chat.Id).ToListAsync(ct);
        if (chatIds.Count == 0) return;

        // Порядок «вложения → сообщения → чаты» не зависит от того, настроено ли каскадное удаление в базе.
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            await db.MessageAttachments.Where(a => a.Message.Chat.UserId == userId).ExecuteDeleteAsync(ct);
            await db.Messages.Where(m => m.Chat.UserId == userId).ExecuteDeleteAsync(ct);
            await db.Chats.Where(chat => chat.UserId == userId).ExecuteDeleteAsync(ct);
            await transaction.CommitAsync(ct);
        }

        // Файлы удаляем после базы: сбой здесь оставит лишние файлы на диске, но не «битые» записи в базе.
        foreach (var chatId in chatIds)
        {
            try
            {
                storage.DeleteChatFiles(chatId);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                log.LogWarning(e, "Не удалось удалить файлы чата {ChatId}", chatId);
            }
        }
    }
}
