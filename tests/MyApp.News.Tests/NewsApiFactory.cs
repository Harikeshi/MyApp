using System.Net.Http.Headers;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using MyApp.Application.Abstractions;
using MyApp.Domain.News;
using MyApp.Infrastructure.Persistence;

namespace MyApp.News.Tests;

/// <summary>
/// Сервис новостей целиком, на SQLite в памяти. Сервис аккаунтов не запущен: его открытые ключи заменены ключом теста
/// (так сервис проверяет токены, но в сеть за ключами не ходит), а имена пользователей отдаёт заглушка.
/// </summary>
public class NewsApiFactory : WebApplicationFactory<Program>
{
    private readonly SqliteConnection _conn = new("DataSource=:memory:");
    private readonly ECDsa _accountsKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    public FakeUserNames Names { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");

        builder.ConfigureTestServices(services =>
        {
            _conn.Open();
            services.AddDbContext<NewsDbContext>(o => o.UseSqlite(_conn));

            services.RemoveAll<IUserNames>();
            services.AddSingleton<IUserNames>(Names);

            services.PostConfigure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, o =>
            {
                var config = new OpenIdConnectConfiguration { Issuer = "cupboard-accounts" };
                config.SigningKeys.Add(new ECDsaSecurityKey(_accountsKey) { KeyId = "accounts-test" });
                o.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(config);
            });
        });
    }

    protected override IHost CreateHost(IHostBuilder builder)
    {
        var host = base.CreateHost(builder);
        using var scope = host.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<NewsDbContext>().GetService<IRelationalDatabaseCreator>().CreateTables();
        return host;
    }

    /// <summary>Токен «от сервиса аккаунтов». user: обычный токен пользователя (есть sid); service: служебный (sid нет).</summary>
    public string Token(
        string? userId = "user-1", string audience = "cupboard-news", string issuer = "cupboard-accounts",
        bool withSession = true, string? scope = null, string? onBehalfOf = null, ECDsa? key = null)
    {
        var now = DateTime.UtcNow;
        var claims = new Dictionary<string, object> { ["aud"] = new[] { audience }, ["jti"] = Guid.NewGuid().ToString("N") };
        if (userId is not null) claims["sub"] = userId;
        if (withSession) claims["sid"] = Guid.NewGuid().ToString();
        if (scope is not null)
        {
            claims["scope"] = scope;
            claims["token_use"] = "service";
        }
        if (onBehalfOf is not null) claims["user"] = onBehalfOf;

        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = issuer,
            IssuedAt = now,
            NotBefore = now,
            Expires = now.AddMinutes(5),
            SigningCredentials = new SigningCredentials(
                new ECDsaSecurityKey(key ?? _accountsKey) { KeyId = "accounts-test" }, SecurityAlgorithms.EcdsaSha256),
            Claims = claims
        });
    }

    public HttpClient ClientFor(string token)
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    /// <summary>Кладёт в базу источник и одну новость; возвращает id новости.</summary>
    public async Task<long> AddNewsItemAsync(string title = "Заголовок")
    {
        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NewsDbContext>();

        var source = new NewsSource { Name = "Источник", FeedUrl = $"https://example.com/{Guid.NewGuid():N}.xml", Topic = NewsTopic.Crypto };
        db.NewsSources.Add(source);
        await db.SaveChangesAsync();

        var item = new NewsItem
        {
            SourceId = source.Id, Topic = NewsTopic.Crypto, ExternalId = Guid.NewGuid().ToString("N"),
            Title = title, Url = "https://example.com/a", PublishedAt = DateTimeOffset.UtcNow, FetchedAt = DateTimeOffset.UtcNow
        };
        db.News.Add(item);
        await db.SaveChangesAsync();
        return item.Id;
    }

    public async Task<int> CommentCountAsync(string userId)
    {
        using var scope = Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<NewsDbContext>().NewsComments.CountAsync(c => c.UserId == userId);
    }

    public ECDsa NewKey() => ECDsa.Create(ECCurve.NamedCurves.nistP256);

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            _conn.Dispose();
            _accountsKey.Dispose();
        }
    }

    public sealed class FakeUserNames : IUserNames
    {
        public Dictionary<string, string> Known { get; } = new();

        public Task<IReadOnlyDictionary<string, string>> GetNamesAsync(IReadOnlyCollection<string> ids, CancellationToken ct) =>
            Task.FromResult<IReadOnlyDictionary<string, string>>(
                ids.Where(Known.ContainsKey).ToDictionary(id => id, id => Known[id]));
    }
}
