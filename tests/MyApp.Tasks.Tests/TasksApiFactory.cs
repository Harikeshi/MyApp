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
using MyApp.Infrastructure.Persistence;

namespace MyApp.Tasks.Tests;

/// <summary>
/// Сервис задач целиком, на SQLite в памяти. Сервис аккаунтов не запущен: его открытые ключи заменены ключом теста
/// (сервис проверяет токены, но в сеть за ключами не ходит), а справочник пользователей это заглушка.
/// </summary>
public class TasksApiFactory : WebApplicationFactory<Program>
{
    private readonly SqliteConnection _conn = new("DataSource=:memory:");
    private readonly ECDsa _accountsKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    public FakeDirectory Directory { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");

        builder.ConfigureTestServices(services =>
        {
            _conn.Open();
            services.AddDbContext<TasksDbContext>(o => o.UseSqlite(_conn));

            services.RemoveAll<IUserDirectory>();
            services.AddSingleton<IUserDirectory>(Directory);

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
        scope.ServiceProvider.GetRequiredService<TasksDbContext>().GetService<IRelationalDatabaseCreator>().CreateTables();
        return host;
    }

    /// <summary>Токен «от сервиса аккаунтов». Обычный токен пользователя (есть sid) или служебный (sid нет, есть scope).</summary>
    public string Token(
        string? userId = "user-1", string audience = "cupboard-tasks", string issuer = "cupboard-accounts",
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

    /// <summary>Новый пользователь: он попадает в справочник (под именем «Test User»), у него свой клиент с токеном.</summary>
    public Task<HttpClient> CreateAuthenticatedClientAsync()
    {
        var id = Guid.NewGuid().ToString("N");
        Directory.Users[id] = "Test User";
        return Task.FromResult(ClientFor(Token(id)));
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

    /// <summary>Заглушка справочника пользователей (в жизни это сервис аккаунтов).</summary>
    public sealed class FakeDirectory : IUserDirectory
    {
        public Dictionary<string, string> Users { get; } = new();

        public Task<IReadOnlyDictionary<string, string>> GetNamesAsync(IReadOnlyCollection<string> ids, CancellationToken ct) =>
            Task.FromResult<IReadOnlyDictionary<string, string>>(ids.Where(Users.ContainsKey).ToDictionary(id => id, id => Users[id]));

        public Task<IReadOnlyList<UserInfo>> SearchAsync(string query, int take, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<UserInfo>>(Users
                .Where(u => u.Value.Contains(query, StringComparison.OrdinalIgnoreCase))
                .Take(take).Select(u => new UserInfo(u.Key, u.Value)).ToList());

        public Task<IReadOnlySet<string>> ExistingIdsAsync(IReadOnlyCollection<string> ids, CancellationToken ct) =>
            Task.FromResult<IReadOnlySet<string>>(ids.Where(Users.ContainsKey).ToHashSet());
    }
}
