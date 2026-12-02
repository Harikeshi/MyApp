namespace MyApp.AiChatApi.Services;

public interface IAttachmentStorage
{
    /// <summary>Сохраняет файл под сгенерированным именем и возвращает относительный путь для MessageAttachment.StoragePath.</summary>
    Task<string> SaveAsync(Guid chatId, Guid attachmentId, Stream content, CancellationToken cancellationToken);

    Task<string> SaveAsync(Guid chatId, Guid attachmentId, byte[] content, CancellationToken cancellationToken);

    Stream OpenRead(string storagePath);

    Task<byte[]> ReadAllBytesAsync(string storagePath, CancellationToken cancellationToken);

    /// <summary>Удаляет с диска один файл вложения. Если его уже нет — ничего не делает.</summary>
    void DeleteFile(string storagePath);

    /// <summary>Удаляет с диска все файлы чата. Если файлов нет — ничего не делает.</summary>
    void DeleteChatFiles(Guid chatId);
}
