namespace MyApp.AiChatApi.Services;

/// <summary>
/// Тип содержимого файлов, созданных моделью. У файла, который оборвался по лимиту длины, к типу добавлена метка
/// incomplete=1 (отдельной колонки нет, поэтому миграция не нужна): по ней сервер просит модель дописать файл,
/// а клиент может показать «файл неполный». При скачивании тип всегда octet-stream, метка наружу не влияет.
/// </summary>
public static class AttachmentKinds
{
    public const string Text = "text/plain; charset=utf-8";
    public const string IncompleteText = "text/plain; charset=utf-8; incomplete=1";

    public static bool IsIncomplete(string? contentType) =>
        contentType is not null && contentType.Contains("incomplete=1", StringComparison.Ordinal);
}
