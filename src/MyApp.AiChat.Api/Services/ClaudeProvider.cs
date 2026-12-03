using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using MyApp.AiChatApi.Settings;
using Microsoft.Extensions.Options;

namespace MyApp.AiChatApi.Services;

public sealed class ClaudeProvider(HttpClient httpClient, IOptions<ClaudeSettings> options) : ILlmProvider
{
    private const string CreateFilesTool = "create_files";

    // Описание инструмента, через который модель отдаёт файлы. Схема — стандартный JSON Schema.
    private static readonly List<object> FileTools =
    [
        new
        {
            name = CreateFilesTool,
            description =
                "Create one or more files for the user to download. Use it whenever the user asks for code, " +
                "documents or a whole project as files or as an archive. Each file has a relative path " +
                "(forward slashes, folders allowed, no leading slash, no '..') and its full text content. " +
                "The user receives the files as downloads or as a zip archive.",
            input_schema = new
            {
                type = "object",
                properties = new
                {
                    files = new
                    {
                        type = "array",
                        items = new
                        {
                            type = "object",
                            properties = new
                            {
                                path = new { type = "string" },
                                content = new { type = "string" }
                            },
                            required = new[] { "path", "content" }
                        }
                    }
                },
                required = new[] { "files" }
            }
        }
    ];

    private readonly ClaudeSettings _settings = options.Value;

    public string ProviderCode => "claude";

    public async Task<LlmResponse> SendAsync(LlmRequest request, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(_settings.ApiKey))
            throw new InvalidOperationException("Не задан API-ключ Claude (Claude__ApiKey).");

        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, _settings.BaseUrl);
        if (_settings.UseBearerAuth)
            httpRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _settings.ApiKey);
        else
            httpRequest.Headers.Add("x-api-key", _settings.ApiKey);
        httpRequest.Headers.Add("anthropic-version", _settings.AnthropicVersion);

        var body = new ClaudeRequest
        {
            Model = request.Model,
            MaxTokens = request.MaxTokens,
            Messages = request.Messages
                .Select(message => new ClaudeRequestMessage
                {
                    Role = message.Role,
                    Content = message.Parts.Select(ToBlock).ToList()
                })
                .ToList(),
            Tools = request.AllowFileOutput ? FileTools : null
        };

        httpRequest.Content = JsonContent.Create(body);

        using var response = await httpClient.SendAsync(httpRequest, cancellationToken);
        var responseBody = await response.Content.ReadAsStringAsync(cancellationToken);

        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"Claude API вернул {(int)response.StatusCode}: " + responseBody);

        var result = JsonSerializer.Deserialize<ClaudeResponse>(responseBody);

        if (result is null)
            throw new InvalidOperationException("Claude API вернул пустой ответ.");

        var text = string.Join(Environment.NewLine, result.Content
            .Where(block => string.Equals(block.Type, "text", StringComparison.OrdinalIgnoreCase))
            .Select(block => block.Text)
            .Where(t => !string.IsNullOrWhiteSpace(t)));

        var files = ExtractFiles(result);

        // Ответ, состоящий только из файлов, допустим.
        if (string.IsNullOrWhiteSpace(text) && files.Count == 0)
            throw new InvalidOperationException("В ответе Claude отсутствует текстовый блок.");

        return new LlmResponse(text, result.Usage?.InputTokens ?? 0, result.Usage?.OutputTokens ?? 0, files);
    }

    private static List<LlmGeneratedFile> ExtractFiles(ClaudeResponse result)
    {
        var files = new List<LlmGeneratedFile>();

        foreach (var block in result.Content.Where(b =>
                     b.Type == "tool_use" && b.Name == CreateFilesTool))
        {
            if (block.Input is not { ValueKind: JsonValueKind.Object } input ||
                !input.TryGetProperty("files", out var array) ||
                array.ValueKind != JsonValueKind.Array)
                continue; // например, ответ оборвался по max_tokens

            foreach (var item in array.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.Object &&
                    item.TryGetProperty("path", out var path) && path.ValueKind == JsonValueKind.String &&
                    item.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.String)
                {
                    files.Add(new LlmGeneratedFile(path.GetString()!, content.GetString()!));
                }
            }
        }

        return files;
    }

    private static ClaudeOutBlock ToBlock(LlmPart part) => part switch
    {
        LlmTextPart t => new ClaudeOutBlock { Type = "text", Text = t.Text },
        LlmImagePart i => new ClaudeOutBlock
        {
            Type = "image",
            Source = new ClaudeSource { MediaType = i.MediaType, Data = Convert.ToBase64String(i.Data) }
        },
        LlmPdfPart p => new ClaudeOutBlock
        {
            Type = "document",
            Source = new ClaudeSource { MediaType = "application/pdf", Data = Convert.ToBase64String(p.Data) }
        },
        _ => throw new InvalidOperationException("Неизвестный тип содержимого сообщения.")
    };

    private sealed class ClaudeRequest
    {
        [JsonPropertyName("model")] public string Model { get; init; } = string.Empty;
        [JsonPropertyName("max_tokens")] public int MaxTokens { get; init; }
        [JsonPropertyName("messages")] public List<ClaudeRequestMessage> Messages { get; init; } = [];

        [JsonPropertyName("tools")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<object>? Tools { get; init; }
    }

    private sealed class ClaudeRequestMessage
    {
        [JsonPropertyName("role")] public string Role { get; init; } = string.Empty;
        [JsonPropertyName("content")] public List<ClaudeOutBlock> Content { get; init; } = [];
    }

    private sealed class ClaudeOutBlock
    {
        [JsonPropertyName("type")] public string Type { get; init; } = string.Empty;

        [JsonPropertyName("text")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Text { get; init; }

        [JsonPropertyName("source")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public ClaudeSource? Source { get; init; }
    }

    private sealed class ClaudeSource
    {
        [JsonPropertyName("type")] public string Type { get; init; } = "base64";
        [JsonPropertyName("media_type")] public string MediaType { get; init; } = string.Empty;
        [JsonPropertyName("data")] public string Data { get; init; } = string.Empty;
    }

    private sealed class ClaudeResponse
    {
        [JsonPropertyName("content")] public List<ClaudeContentBlock> Content { get; init; } = [];
        [JsonPropertyName("usage")] public ClaudeUsage? Usage { get; init; }
    }

    private sealed class ClaudeContentBlock
    {
        [JsonPropertyName("type")] public string Type { get; init; } = string.Empty;
        [JsonPropertyName("text")] public string? Text { get; init; }
        [JsonPropertyName("name")] public string? Name { get; init; }
        [JsonPropertyName("input")] public JsonElement? Input { get; init; }
    }

    private sealed class ClaudeUsage
    {
        [JsonPropertyName("input_tokens")] public int InputTokens { get; init; }
        [JsonPropertyName("output_tokens")] public int OutputTokens { get; init; }
    }
}
