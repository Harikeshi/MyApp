using MyApp.AiChatApi.Settings;
using Microsoft.Extensions.Options;

namespace MyApp.AiChatApi.Services;

public sealed class AttachmentStorage : IAttachmentStorage
{
    private readonly string _root;

    public AttachmentStorage(IOptions<StorageSettings> options, IHostEnvironment environment, ILogger<AttachmentStorage> log)
    {
        var configured = ExpandHome(options.Value.RootPath);
        var root = string.IsNullOrWhiteSpace(configured)
            ? Path.Combine(environment.ContentRootPath, "App_Data", "files")
            : configured;

        _root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));

        // Файлы внутри каталога приложения теряются при выкладке (новый релиз в новом каталоге, rsync --delete).
        var appRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(environment.ContentRootPath));
        if (_root.StartsWith(appRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            if (environment.IsProduction())
                throw new InvalidOperationException(
                    $"Storage:RootPath ({_root}) внутри каталога приложения: файлы пропадут при выкладке. " +
                    "Задайте каталог вне приложения, например Storage__RootPath=/var/lib/aichat/files");
            log.LogWarning("Файлы чатов хранятся внутри каталога приложения ({Root}): только для разработки", _root);
        }

        Directory.CreateDirectory(_root);
    }

    /// <summary>«~/...» раскрывается в домашний каталог: сам .NET этого не делает и создал бы папку с именем «~».</summary>
    private static string ExpandHome(string path) =>
        path == "~" || path.StartsWith("~/", StringComparison.Ordinal)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), path.Length > 2 ? path[2..] : "")
            : path;

    public async Task<string> SaveAsync(Guid chatId, Guid attachmentId, Stream content, CancellationToken cancellationToken)
    {
        // Имя на диске генерируется нами: имя из запроса пользователя в пути не участвует.
        var relative = $"{chatId:N}/{attachmentId:N}.bin";
        var full = Resolve(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);

        await using var target = new FileStream(full, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
        await content.CopyToAsync(target, cancellationToken);
        return relative;
    }

    public async Task<string> SaveAsync(Guid chatId, Guid attachmentId, byte[] content, CancellationToken cancellationToken)
    {
        using var stream = new MemoryStream(content, writable: false);
        return await SaveAsync(chatId, attachmentId, stream, cancellationToken);
    }

    public Stream OpenRead(string storagePath) =>
        new FileStream(Resolve(storagePath), FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);

    public Task<byte[]> ReadAllBytesAsync(string storagePath, CancellationToken cancellationToken) =>
        File.ReadAllBytesAsync(Resolve(storagePath), cancellationToken);

    public void DeleteFile(string storagePath)
    {
        var full = Resolve(storagePath);
        if (File.Exists(full))
            File.Delete(full);
    }

    public void DeleteChatFiles(Guid chatId)
    {
        // каталог чата строится только из Guid, имя из запроса в пути не участвует
        var directory = Resolve(chatId.ToString("N"));
        if (Directory.Exists(directory))
            Directory.Delete(directory, recursive: true);
    }

    private string Resolve(string relative)
    {
        var full = Path.GetFullPath(Path.Combine(_root, relative));
        if (!full.StartsWith(_root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new InvalidOperationException("Недопустимый путь к файлу.");
        return full;
    }
}
