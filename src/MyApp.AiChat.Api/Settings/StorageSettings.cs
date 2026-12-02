namespace MyApp.AiChatApi.Settings;

public sealed class StorageSettings
{
    public const string SectionName = "Storage";

    /// <summary>
    /// Каталог для файлов. ВАЖНО: на сервере укажите путь ВНЕ каталога приложения
    /// (например /var/lib/aichat/files), иначе деплой с rsync --delete сотрёт файлы.
    /// Пусто = {ContentRoot}/App_Data/files (для локальной разработки).
    /// </summary>
    public string RootPath { get; set; } = string.Empty;

    public long MaxFileBytes { get; set; } = 20 * 1024 * 1024;
    public long MaxRequestBytes { get; set; } = 40 * 1024 * 1024;
    public int MaxFilesPerMessage { get; set; } = 10;
    public int MaxGeneratedFiles { get; set; } = 50;

    // Лимиты распаковки ZIP (защита от zip-бомб)
    public int ZipMaxEntries { get; set; } = 2000;
    public long ZipMaxEntryBytes { get; set; } = 128 * 1024;
    public long ZipMaxTotalTextBytes { get; set; } = 600 * 1024;
}
