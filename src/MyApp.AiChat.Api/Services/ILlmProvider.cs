namespace MyApp.AiChatApi.Services;

public abstract record LlmPart;

public sealed record LlmTextPart(string Text) : LlmPart;

public sealed record LlmImagePart(string MediaType, byte[] Data) : LlmPart;

public sealed record LlmPdfPart(byte[] Data) : LlmPart;

public sealed record LlmMessage(
    string Role,
    IReadOnlyList<LlmPart> Parts);

/// <param name="AllowFileOutput">Разрешить модели возвращать файлы (через инструмент create_files).</param>
public sealed record LlmRequest(
    string Model,
    int MaxTokens,
    IReadOnlyCollection<LlmMessage> Messages,
    bool AllowFileOutput = false);

public sealed record LlmGeneratedFile(string Path, string Content);

public sealed record LlmResponse(
    string Content,
    int InputTokens,
    int OutputTokens,
    IReadOnlyList<LlmGeneratedFile>? Files = null);

public interface ILlmProvider
{
    string ProviderCode { get; }

    Task<LlmResponse> SendAsync(
        LlmRequest request,
        CancellationToken cancellationToken = default);
}
