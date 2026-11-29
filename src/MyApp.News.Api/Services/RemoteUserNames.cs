using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;
using MyApp.Application.Abstractions;
using MyApp.Infrastructure.Auth;

namespace MyApp.NewsApi.Services;

/// <summary>Где живёт сервис аккаунтов (MyApp.Web). Настройка Services:Accounts:BaseUrl.</summary>
public sealed class AccountsServiceOptions
{
    public string BaseUrl { get; set; } = "http://127.0.0.1:5247";
}

/// <summary>
/// Имена авторов комментариев. У сервиса новостей нет доступа к базе аккаунтов, поэтому имена спрашиваются у сервиса
/// аккаунтов: POST /internal/users/names со СЛУЖЕБНЫМ токеном новостей (подписан ключом, который есть только здесь,
/// действует минуту, право только на «узнать имена»). Ответы кэшируются на две минуты. Если аккаунты недоступны,
/// лента и комментарии всё равно работают: имя показывается как «Пользователь».
/// </summary>
public sealed class RemoteUserNames(
    HttpClient http, ServiceTokenFactory tokens, IMemoryCache cache, ILogger<RemoteUserNames> log) : IUserNames
{
    private static readonly TimeSpan Ttl = TimeSpan.FromMinutes(2);
    private const string KeyPrefix = "user-name:";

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
            using var request = new HttpRequestMessage(HttpMethod.Post, "internal/users/names")
            {
                Content = JsonContent.Create(new { ids = missing })
            };
            request.Headers.Authorization = new("Bearer", tokens.Create(AuthOptions.MainAudience, "users:names"));

            using var response = await http.SendAsync(request, ct);
            response.EnsureSuccessStatusCode();

            var names = await response.Content.ReadFromJsonAsync<Dictionary<string, string>>(ct) ?? [];
            foreach (var (id, name) in names)
            {
                cache.Set(KeyPrefix + id, name, Ttl);
                result[id] = name;
            }
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException)
        {
            if (!ct.IsCancellationRequested)
                log.LogWarning(e, "Не удалось получить имена пользователей у сервиса аккаунтов");
        }

        return result;
    }
}
