using System.Collections.Concurrent;
using System.Diagnostics;

namespace MyApp.AiChatApi.Services;

/// <summary>
/// Какие чаты сейчас ждут ответа модели и как идёт генерация. Живёт в памяти процесса (сервис работает в одном
/// экземпляре): нужен, чтобы браузер мог спросить «что происходит» и показать прошедшее время, число токенов и
/// имя файла, который сейчас пишется, а также чтобы второй запрос в тот же чат не запускал вторую (платную) генерацию.
/// </summary>
public sealed class GenerationTracker
{
    private readonly ConcurrentDictionary<Guid, Generation> _active = new();

    /// <summary>Занимает чат. null — в этом чате ответ уже генерируется.</summary>
    public Generation? TryBegin(Guid chatId, string userId)
    {
        var generation = new Generation(this, chatId, userId);
        return _active.TryAdd(chatId, generation) ? generation : null;
    }

    /// <summary>Состояние генерации в чате. Чужие чаты не показываются (null).</summary>
    public GenerationSnapshot? Snapshot(Guid chatId, string userId) =>
        _active.TryGetValue(chatId, out var generation) && generation.UserId == userId ? generation.Snapshot() : null;

    internal void End(Generation generation) =>
        _active.TryRemove(new KeyValuePair<Guid, Generation>(generation.ChatId, generation));
}

public sealed class Generation(GenerationTracker owner, Guid chatId, string userId) : IProgress<LlmProgress>, IDisposable
{
    private readonly long _started = Stopwatch.GetTimestamp();
    private readonly DateTime _startedUtc = DateTime.UtcNow;
    private readonly object _lock = new();
    private LlmProgress _last = new("waiting", 0, null, 0);
    private int _disposed;

    public Guid ChatId { get; } = chatId;
    public string UserId { get; } = userId;

    public void Report(LlmProgress value)
    {
        lock (_lock) _last = value;
    }

    public GenerationSnapshot Snapshot()
    {
        LlmProgress last;
        lock (_lock) last = _last;

        return new GenerationSnapshot(
            Busy: true,
            Phase: last.Phase,
            ElapsedSeconds: (int)Stopwatch.GetElapsedTime(_started).TotalSeconds,
            OutputTokens: last.OutputTokens,
            CurrentFile: last.CurrentFile,
            FilesDone: last.FilesDone,
            StartedAt: _startedUtc);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0) owner.End(this);
    }
}

/// <param name="Phase">idle — ничего не идёт; waiting — запрос ушёл, модель читает историю; text — пишет текст; file — пишет файл.</param>
/// <param name="OutputTokens">Сколько токенов ответа уже получено (во время генерации — оценка).</param>
public sealed record GenerationSnapshot(
    bool Busy, string Phase, int ElapsedSeconds, int OutputTokens, string? CurrentFile, int FilesDone, DateTime? StartedAt)
{
    public static GenerationSnapshot Idle { get; } = new(false, "idle", 0, 0, null, 0, null);
}
