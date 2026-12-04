namespace MyApp.AiChatApi.Services;

public abstract record LlmPart;

public sealed record LlmTextPart(string Text) : LlmPart;

public sealed record LlmImagePart(string MediaType, byte[] Data) : LlmPart;

public sealed record LlmPdfPart(byte[] Data) : LlmPart;

public sealed record LlmMessage(
    string Role,
    IReadOnlyList<LlmPart> Parts);

/// <summary>Как идёт генерация: Phase = waiting | text | file; OutputTokens — оценка по длине полученного текста.</summary>
public sealed record LlmProgress(string Phase, int OutputTokens, string? CurrentFile, int FilesDone);

/// <param name="AllowFileOutput">Разрешить модели возвращать файлы (через инструмент create_files).</param>
/// <param name="Progress">Куда сообщать ход генерации (необязательно).</param>
public sealed record LlmRequest(
    string Model,
    int MaxTokens,
    IReadOnlyCollection<LlmMessage> Messages,
    bool AllowFileOutput = false,
    IProgress<LlmProgress>? Progress = null);

/// <param name="Append">Дописать Content в конец уже созданного файла с этим путём (продолжение оборванного файла).</param>
/// <param name="Incomplete">Файл оборвался по лимиту длины: Content — только то, что успело прийти.</param>
public sealed record LlmGeneratedFile(string Path, string Content, bool Append = false, bool Incomplete = false);

public sealed record LlmResponse(
    string Content,
    int InputTokens,
    int OutputTokens,
    IReadOnlyList<LlmGeneratedFile>? Files = null,
    bool Truncated = false);   // ответ оборван по лимиту длины (max_tokens)

public interface ILlmProvider
{
    string ProviderCode { get; }

    Task<LlmResponse> SendAsync(
        LlmRequest request,
        CancellationToken cancellationToken = default);
}
