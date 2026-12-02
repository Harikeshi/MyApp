using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;
using MyApp.Application.Abstractions;
using MyApp.Infrastructure.Auth;

namespace MyApp.TasksApi.Services;

/// <summary>
/// Справочник пользователей. У сервиса задач нет доступа к базе аккаунтов, поэтому он спрашивает у сервиса аккаунтов
/// (POST /internal/users/...) со СЛУЖЕБНЫМ токеном задач: подписан ключом, который есть только здесь, живёт минуту.
///  * имена (для карточек задач и проектов): кэш на 2 минуты; сервис аккаунтов недоступен: «Пользователь», всё работает;
///  * существование пользователей (проверка ответственных проекта): при недоступности аккаунтов ОШИБКА, а не «все существуют»:
///    проверка безопасности не должна молча пропускаться;
///  * поиск пользователей (выбор ответственных): при недоступности пустой список.
/// </summary>
public sealed class RemoteUserDirectory(
    HttpClient http, ServiceTokenFactory tokens, IMemoryCache cache, ILogger<RemoteUserDirectory> log) : IUserDirectory
{
    private static readonly TimeSpan Ttl = TimeSpan.FromMinutes(2);
    private const string KeyPrefix = "user-name:";
    private const string Scope = "users:lookup";

    public async Task<IReadOnlyDictionary<string, string>> GetNamesAsync(IReadOnlyCollection<string> ids, CancellationToken ct)
    {
        var result = new Dictionary<string, string>();
        var missing = new List<string>();
        foreach (var id in ids.Distinct())
        {
            if (cache.TryGetValue(KeyPrefix + id, out string? name) && name is not null) result[id] = name;
            else missing.Add(id);
        }
        if (missing.Count == 0) return result;

        try
        {
            var names = await PostAsync<Dictionary<string, string>>("internal/users/names", new { ids = missing }, ct) ?? [];
            foreach (var (id, name) in names)
            {
                cache.Set(KeyPrefix + id, name, Ttl);
                result[id] = name;
            }
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException)
        {
            if (!ct.IsCancellationRequested) log.LogWarning(e, "Не удалось получить имена пользователей у сервиса аккаунтов");
        }
        return result;
    }

    public async Task<IReadOnlySet<string>> ExistingIdsAsync(IReadOnlyCollection<string> ids, CancellationToken ct) =>
        (await PostAsync<List<string>>("internal/users/exist", new { ids }, ct) ?? []).ToHashSet();

    public async Task<IReadOnlyList<UserInfo>> SearchAsync(string query, int take, CancellationToken ct)
    {
        try
        {
            return await PostAsync<List<UserInfo>>("internal/users/search", new { query, take }, ct) ?? [];
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException)
        {
            if (!ct.IsCancellationRequested) log.LogWarning(e, "Не удалось выполнить поиск пользователей у сервиса аккаунтов");
            return [];
        }
    }

    private async Task<T?> PostAsync<T>(string path, object body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        request.Headers.Authorization = new("Bearer", tokens.Create(AuthOptions.MainAudience, Scope));

        using var response = await http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<T>(JsonSerializerOptions.Web, ct);
    }
}
