using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using MyApp.AiChatApi.Settings;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace MyApp.AiChatApi.Services;

public sealed class ClaudeProvider(
    HttpClient httpClient, IOptions<ClaudeSettings> options, ILogger<ClaudeProvider> log) : ILlmProvider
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
                "The user receives the files as downloads or as a zip archive. The length of ONE response is limited, " +
                "and a response that hits the limit is cut mid-file: keep every file under about 400 lines " +
                "(split bigger ones into several files), put the most important files first, and if the whole task " +
                "does not fit, create what fits, say in text what is left and stop. To finish a file that was cut " +
                "off earlier, send it again with append=true and only the missing tail as content.",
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
                                content = new { type = "string" },
                                append = new
                                {
                                    type = "boolean",
                                    description =
                                        "true: append content to the end of the already created file with the same path " +
                                        "(only to finish a file that was cut off); default false"
                                }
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

        var messages = request.Messages
            .Select(message => new ClaudeRequestMessage
            {
                Role = message.Role,
                Content = message.Parts.Select(ToBlock).ToList()
            })
            .ToList();

        if (_settings.PromptCaching)
            MarkCacheBreakpoints(messages, _settings.PromptCacheTtl);

        var body = new ClaudeRequest
        {
            Model = request.Model,
            MaxTokens = request.MaxTokens,
            Messages = messages,
            Tools = request.AllowFileOutput ? FileTools : null,
            Stream = _settings.Streaming
        };

        httpRequest.Content = JsonContent.Create(body);

        // Ответ приходит потоком: так видно, что модель работает, и при обрыве (лимит длины, сбой сети, таймаут)
        // остаётся всё, что успело прийти, а не пустое место.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(Math.Max(1, _settings.RequestTimeoutMinutes)));

        request.Progress?.Report(new LlmProgress("waiting", 0, null, 0));

        using var response = await httpClient.SendAsync(httpRequest, HttpCompletionOption.ResponseHeadersRead, timeout.Token);

        if (!response.IsSuccessStatusCode)
        {
            var errorBody = await response.Content.ReadAsStringAsync(cancellationToken);
            throw new HttpRequestException($"Claude API вернул {(int)response.StatusCode}: " + errorBody);
        }

        var state = new StreamState();
        if (!_settings.Streaming)
        {
            ReadWholeResponse(await response.Content.ReadAsStringAsync(timeout.Token), state);
        }
        else
        {
            try
            {
                await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
                using var reader = new StreamReader(stream, Encoding.UTF8);

                while (await reader.ReadLineAsync(timeout.Token) is { } line)
                {
                    if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;

                    var data = line[5..].Trim();
                    if (data.Length == 0) continue;

                    try
                    {
                        using var document = JsonDocument.Parse(data);
                        ApplyEvent(document.RootElement, state, request.Progress);
                    }
                    catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException)
                    {
                        log.LogWarning(exception, "Не удалось разобрать событие потока Claude");
                    }

                    if (state.Error is not null) break;
                }
            }
            catch (Exception exception) when (
                exception is IOException or HttpRequestException ||
                (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested))
            {
                // таймаут или обрыв соединения посреди ответа: сохраняем то, что уже пришло
                state.Error = exception is OperationCanceledException ? "таймаут ожидания ответа" : exception.Message;
            }
        }

        if (state.Error is not null)
            log.LogWarning("Поток Claude прерван: {Error}", state.Error);

        var text = string.Join(Environment.NewLine, state.Blocks.OrderBy(b => b.Key).Select(b => b.Value)
            .Where(block => block.Type == "text")
            .Select(block => block.Text.ToString())
            .Where(t => !string.IsNullOrWhiteSpace(t)));

        var files = new List<LlmGeneratedFile>();
        foreach (var block in state.Blocks.OrderBy(b => b.Key).Select(b => b.Value)
                     .Where(b => b.Type == "tool_use" && b.Name == CreateFilesTool))
        {
            foreach (var item in PartialFilesParser.Parse(block.Text.ToString()))
                files.Add(new LlmGeneratedFile(item.Path, item.Content, item.Append, Incomplete: !item.Complete));
        }

        // Лимит длины или обрыв потока: ответ можно продолжить. Недописанный файл остаётся (с пометкой),
        // а не выбрасывается, иначе один большой файл «съедал» бы все токены ответа впустую.
        var truncated = state.StopReason is null || state.StopReason == "max_tokens";

        if (state.Blocks.Count == 0)
            throw new HttpRequestException("Claude API: поток закончился до начала ответа" + (state.Error is null ? "." : ": " + state.Error));

        // Ответ, состоящий только из файлов, допустим. Оборванный ответ тоже: его можно продолжить.
        if (string.IsNullOrWhiteSpace(text) && files.Count == 0 && !truncated)
            throw new InvalidOperationException("В ответе Claude отсутствует текстовый блок.");

        // input_tokens в ответе не включает то, что прочитано из кэша или записано в него: суммируем, чтобы в чате
        // и в статистике оставался полный размер запроса (как и раньше, когда кэша не было).
        var inputTotal = state.InputTokens + state.CacheCreationTokens + state.CacheReadTokens;
        var outputTokens = state.OutputTokens > 1 ? state.OutputTokens : state.Chars / 3;

        log.LogInformation(
            "Claude {Model}: вход {Input}, из кэша {CacheRead}, записано в кэш {CacheWrite}, выход {Output}, stop_reason={Stop}{Interrupted}",
            request.Model, state.InputTokens, state.CacheReadTokens, state.CacheCreationTokens, outputTokens,
            state.StopReason ?? "нет", state.Error is null ? "" : " (поток прерван)");

        return new LlmResponse(text, inputTotal, outputTokens, files, truncated);
    }

    // ---------- разбор потока (SSE) ----------

    private static readonly Regex PathKey = new(@"(?<!\\)""path""\s*:\s*""((?:[^""\\]|\\.)*)""", RegexOptions.Compiled);

    private sealed class BlockState
    {
        public string Type = string.Empty;
        public string? Name;
        public readonly StringBuilder Text = new();
        public bool Closed;
        public int ScanFrom;
        public int FilesStarted;
        public string? CurrentPath;
    }

    private sealed class StreamState
    {
        public readonly Dictionary<int, BlockState> Blocks = new();
        public string? StopReason;
        public string? Error;
        public int InputTokens, CacheCreationTokens, CacheReadTokens, OutputTokens;
        public int Chars;
        public long LastReport;
    }

    /// <summary>Ответ без потока (Streaming = false): тот же результат, что и из потока.</summary>
    private static void ReadWholeResponse(string json, StreamState state)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;

        if (root.TryGetProperty("usage", out var usage)) ReadUsage(usage, state);
        if (root.TryGetProperty("stop_reason", out var stop) && stop.ValueKind == JsonValueKind.String)
            state.StopReason = stop.GetString();

        if (!root.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array) return;

        var index = 0;
        foreach (var item in content.EnumerateArray())
        {
            var block = new BlockState
            {
                Type = item.TryGetProperty("type", out var type) ? type.GetString() ?? string.Empty : string.Empty,
                Name = item.TryGetProperty("name", out var name) ? name.GetString() : null,
                Closed = true
            };

            if (block.Type == "text" && item.TryGetProperty("text", out var text))
                block.Text.Append(text.GetString());
            else if (block.Type == "tool_use" && item.TryGetProperty("input", out var input))
                block.Text.Append(input.GetRawText());

            state.Blocks[index++] = block;
        }
    }

    private static void ApplyEvent(JsonElement ev, StreamState state, IProgress<LlmProgress>? progress)
    {
        if (!ev.TryGetProperty("type", out var typeElement)) return;

        switch (typeElement.GetString())
        {
            case "message_start":
                if (ev.TryGetProperty("message", out var message) && message.TryGetProperty("usage", out var startUsage))
                    ReadUsage(startUsage, state);
                break;

            case "content_block_start":
            {
                var block = ev.GetProperty("content_block");
                var created = new BlockState
                {
                    Type = block.GetProperty("type").GetString() ?? string.Empty,
                    Name = block.TryGetProperty("name", out var name) ? name.GetString() : null
                };
                if (created.Type == "text" && block.TryGetProperty("text", out var initial) && initial.GetString() is { Length: > 0 } first)
                {
                    created.Text.Append(first);
                    state.Chars += first.Length;
                }

                state.Blocks[ev.GetProperty("index").GetInt32()] = created;
                Report(state, progress, force: true);
                break;
            }

            case "content_block_delta":
            {
                if (!state.Blocks.TryGetValue(ev.GetProperty("index").GetInt32(), out var block)) break;

                var delta = ev.GetProperty("delta");
                var chunk = delta.GetProperty("type").GetString() switch
                {
                    "text_delta" => delta.GetProperty("text").GetString(),
                    "input_json_delta" => delta.GetProperty("partial_json").GetString(),
                    _ => null
                };

                if (!string.IsNullOrEmpty(chunk))
                {
                    block.Text.Append(chunk);
                    state.Chars += chunk.Length;
                    Report(state, progress, force: false);
                }

                break;
            }

            case "content_block_stop":
                if (state.Blocks.TryGetValue(ev.GetProperty("index").GetInt32(), out var closed))
                {
                    ScanPaths(closed);
                    closed.Closed = true;
                    Report(state, progress, force: true);
                }

                break;

            case "message_delta":
                if (ev.TryGetProperty("delta", out var messageDelta) &&
                    messageDelta.TryGetProperty("stop_reason", out var stop) && stop.ValueKind == JsonValueKind.String)
                    state.StopReason = stop.GetString();
                if (ev.TryGetProperty("usage", out var deltaUsage))
                    ReadUsage(deltaUsage, state);
                break;

            case "error":
                state.Error = ev.TryGetProperty("error", out var error) && error.TryGetProperty("message", out var errorMessage)
                    ? errorMessage.GetString() ?? "ошибка потока"
                    : "ошибка потока";
                break;
        }
    }

    private static void ReadUsage(JsonElement usage, StreamState state)
    {
        if (usage.TryGetProperty("input_tokens", out var input) && input.TryGetInt32(out var i)) state.InputTokens = i;
        if (usage.TryGetProperty("cache_creation_input_tokens", out var write) && write.TryGetInt32(out var w)) state.CacheCreationTokens = w;
        if (usage.TryGetProperty("cache_read_input_tokens", out var read) && read.TryGetInt32(out var r)) state.CacheReadTokens = r;
        if (usage.TryGetProperty("output_tokens", out var output) && output.TryGetInt32(out var o)) state.OutputTokens = o;
    }

    /// <summary>Ищет в уже пришедшей части вызова create_files имена файлов (каждый новый path — новый файл).</summary>
    private static void ScanPaths(BlockState block)
    {
        if (block.Type != "tool_use") return;

        var text = block.Text.ToString();
        if (block.ScanFrom >= text.Length) return;

        foreach (Match match in PathKey.Matches(text, block.ScanFrom))
        {
            block.FilesStarted++;
            block.CurrentPath = match.Groups[1].Value.Replace("\\/", "/");
            block.ScanFrom = match.Index + match.Length;
        }
    }

    private static void Report(StreamState state, IProgress<LlmProgress>? progress, bool force)
    {
        if (progress is null) return;

        var now = Stopwatch.GetTimestamp();
        if (!force && Stopwatch.GetElapsedTime(state.LastReport, now) < TimeSpan.FromMilliseconds(300)) return;
        state.LastReport = now;

        var active = state.Blocks.OrderByDescending(b => b.Key).Select(b => b.Value).FirstOrDefault(b => !b.Closed);
        if (active is { Type: "tool_use" }) ScanPaths(active);

        var filesDone = state.Blocks.Values
            .Where(b => b.Type == "tool_use")
            .Sum(b => b.Closed ? b.FilesStarted : Math.Max(0, b.FilesStarted - 1));

        var phase = active switch
        {
            null => state.Blocks.Count == 0 ? "waiting" : "text",
            { Type: "tool_use" } => "file",
            _ => "text"
        };

        progress.Report(new LlmProgress(
            phase, Math.Max(state.Chars / 3, state.OutputTokens), active is { Type: "tool_use" } ? active.CurrentPath : null, filesDone));
    }

    /// <summary>
    /// Точки кэширования (cache_control) на конце трёх последних сообщений (API допускает до четырёх).
    /// Следующий запрос начинается с тех же сообщений, и в нём граница предыдущего запроса (конец его последнего
    /// сообщения) опять помечена: кэш находится точно, без поиска назад по блокам (он смотрит не дальше 20 блоков,
    /// а в сообщении с ZIP их может быть сотни). Меньше минимальной длины (около 1–4 тыс. токенов) кэш просто не создаётся.
    /// </summary>
    private static void MarkCacheBreakpoints(List<ClaudeRequestMessage> messages, string ttl)
    {
        for (var i = Math.Max(0, messages.Count - 3); i < messages.Count; i++)
        {
            var content = messages[i].Content;
            if (content.Count > 0)
                content[^1].CacheControl = new ClaudeCacheControl { Ttl = ttl == "1h" ? "1h" : null };
        }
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
        [JsonPropertyName("stream")] public bool Stream { get; init; }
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
        [JsonPropertyName("type")] 
        public string Type { get; init; } = string.Empty;

        [JsonPropertyName("text")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Text { get; init; }

        [JsonPropertyName("source")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public ClaudeSource? Source { get; init; }

        [JsonPropertyName("cache_control")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public ClaudeCacheControl? CacheControl { get; set; }
    }

    private sealed class ClaudeCacheControl
    {
        [JsonPropertyName("type")] 
        public string Type { get; init; } = "ephemeral";

        [JsonPropertyName("ttl")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Ttl { get; init; }
    }

    private sealed class ClaudeSource
    {
        [JsonPropertyName("type")] 
        public string Type { get; init; } = "base64";
        [JsonPropertyName("media_type")] 
        public string MediaType { get; init; } = string.Empty;
        [JsonPropertyName("data")] 
        public string Data { get; init; } = string.Empty;
    }
}
