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
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using MyApp.AiChatApi.Data;
using MyApp.AiChatApi.Entities;

namespace MyApp.AiChat.Tests;

/// <summary>
/// Сервис чатов целиком, на SQLite в памяти. Сервис аккаунтов не запущен: его открытые ключи заменены ключом теста.
/// К модели (Claude) тесты не обращаются.
/// </summary>
public class AiChatApiFactory : WebApplicationFactory<Program>
{
    private readonly SqliteConnection _conn = new("DataSource=:memory:");
    private readonly ECDsa _accountsKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly string _files = Path.Combine(Path.GetTempPath(), "aichat-tests-" + Guid.NewGuid().ToString("N"));

    public static readonly Guid ModelId = Guid.Parse("11111111-1111-1111-1111-111111111111");

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("Storage:RootPath", _files);

        builder.ConfigureTestServices(services =>
        {
            _conn.Open();
            services.AddDbContext<AiChatDbContext>(o => o.UseSqlite(_conn));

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
        var db = scope.ServiceProvider.GetRequiredService<AiChatDbContext>();
        db.GetService<IRelationalDatabaseCreator>().CreateTables();

        db.Providers.Add(new Provider { Id = 1, Code = "claude", Name = "Anthropic Claude" });
        db.Models.Add(new Model { Id = ModelId, ProviderId = 1, Code = "test-model", DisplayName = "Test", IsActive = true });
        db.SaveChanges();
        return host;
    }

    /// <summary>Токен «от сервиса аккаунтов»: пользователя (есть sid) или служебный (sid нет, есть scope).</summary>
    public string Token(
        string? userId = "user-1", string audience = "cupboard-chat", string issuer = "cupboard-accounts",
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

    public ECDsa NewKey() => ECDsa.Create(ECCurve.NamedCurves.nistP256);

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            _conn.Dispose();
            _accountsKey.Dispose();
            try { Directory.Delete(_files, recursive: true); } catch (IOException) { }
        }
    }
}
