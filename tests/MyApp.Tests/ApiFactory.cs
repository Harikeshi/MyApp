using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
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
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Http;
using MyApp.Application.Abstractions;
using MyApp.Infrastructure.Auth;
using MyApp.Web.Internal;
using MyApp.Infrastructure.Identity;
using MyApp.Infrastructure.Persistence; 
using MyApp.Web.Services;

namespace MyApp.Tests;

public class ApiFactory : WebApplicationFactory<Program>
{
    private readonly SqliteConnection _conn = new("DataSource=:memory:");

    // Ключ «сервиса новостей» для тестов: им подписываются служебные токены, которые MyApp принимает на /internal/**.
    private readonly ECDsa _newsKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly ECDsa _tasksKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    private static StaticConfigurationManager<OpenIdConnectConfiguration> StaticKeys(string issuer, ECDsa key, string kid)
    {
        var config = new OpenIdConnectConfiguration { Issuer = issuer };
        config.SigningKeys.Add(new ECDsaSecurityKey(key) { KeyId = kid });
        return new StaticConfigurationManager<OpenIdConnectConfiguration>(config);
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("RateLimit:AuthPerMinute", "100000");

        builder.ConfigureTestServices(services =>
        {
            _conn.Open();
            // три модуля на одном соединении: SQLite в памяти (схемы accounts, tasks, news он игнорирует)
            services.AddDbContext<AccountsDbContext>(o => o.UseSqlite(_conn));
            services.AddSingleton<CapturingEmailSender>();
            services.AddSingleton<IEmailSender<ApplicationUser>>(sp => sp.GetRequiredService<CapturingEmailSender>());

            // Сервис новостей в тестах не запущен: его служебные вызовы подменяем заглушкой, а его открытые ключи
            // вместо загрузки по сети берём из ключа теста.
            services.RemoveAll<IUserDataPurger>();
            services.AddSingleton(new FakeNewsPurger("news"));
            services.AddSingleton(new FakeTasksPurger("tasks"));
            services.AddScoped<IUserDataPurger>(sp => sp.GetRequiredService<FakeNewsPurger>());
            services.AddScoped<IUserDataPurger>(sp => sp.GetRequiredService<FakeTasksPurger>());
            services.PostConfigure<JwtBearerOptions>(InternalServices.NewsScheme, o => o.ConfigurationManager = StaticKeys("cupboard-news", _newsKey, "news-test"));
            services.PostConfigure<JwtBearerOptions>(InternalServices.TasksScheme, o => o.ConfigurationManager = StaticKeys("cupboard-tasks", _tasksKey, "tasks-test"));

            // TestServer не сообщает адрес клиента, а /internal/** пускает только loopback: подставляем 127.0.0.1
            services.AddSingleton<IStartupFilter, LoopbackStartupFilter>();

            // в тестах AiChat не запущен: очистку его данных подменяем заглушкой
            services.AddSingleton<FakeChatDataCleaner>();
            services.AddSingleton<IChatDataCleaner>(sp => sp.GetRequiredService<FakeChatDataCleaner>());
        });
    }

    public CapturingEmailSender Emails => Services.GetRequiredService<CapturingEmailSender>();

    public FakeChatDataCleaner ChatCleaner => Services.GetRequiredService<FakeChatDataCleaner>();

    public FakeNewsPurger NewsPurger => Services.GetRequiredService<FakeNewsPurger>();

    public FakeTasksPurger TasksPurger => Services.GetRequiredService<FakeTasksPurger>();

    /// <summary>Служебный токен «от сервиса новостей» (подписан ключом теста, который MyApp считает ключом новостей).</summary>
    public string CreateNewsServiceToken(string scope = "users:names", string audience = "cupboard-main", string tokenUse = "service") =>
        CreateServiceToken("cupboard-news", _newsKey, "news-test", scope, audience, tokenUse);

    /// <summary>Служебный токен «от сервиса задач».</summary>
    public string CreateTasksServiceToken(string scope = "users:lookup", string audience = "cupboard-main", string tokenUse = "service") =>
        CreateServiceToken("cupboard-tasks", _tasksKey, "tasks-test", scope, audience, tokenUse);

    private static string CreateServiceToken(string issuer, ECDsa key, string kid, string scope, string audience, string tokenUse)
    {
        var now = DateTime.UtcNow;
        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = issuer,
            IssuedAt = now,
            NotBefore = now,
            Expires = now.AddMinutes(1),
            SigningCredentials = new SigningCredentials(new ECDsaSecurityKey(key) { KeyId = kid }, SecurityAlgorithms.EcdsaSha256),
            Claims = new Dictionary<string, object>
            {
                ["sub"] = $"service:{issuer}",
                ["token_use"] = tokenUse,
                ["scope"] = scope,
                ["aud"] = audience
            }
        });
    }

    public const string DefaultPassword = "Test123!xyz";

    public async Task<string> CreateConfirmedUserAsync()
    {
        var email = $"{Guid.NewGuid():N}@example.com";
        var client = CreateClient();

        (await client.PostAsJsonAsync("/account/register",
             new { email, password = DefaultPassword, displayName = "Test User" })).EnsureSuccessStatusCode();

        using var scope = Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = (await users.FindByEmailAsync(email))!;
        var token = await users.GenerateEmailConfirmationTokenAsync(user);
        Assert.True((await users.ConfirmEmailAsync(user, token)).Succeeded);
        return email;
    }

    public async Task<LoginTokens> LoginAsync(string email, string password = DefaultPassword)
    {
        // client = mobile: refresh-токен приходит в теле ответа (браузер получил бы его только в cookie)
        var response = await CreateClient().PostAsJsonAsync("/auth/login", new { email, password, client = "mobile" });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<LoginTokens>())!;
    }

    public async Task<HttpClient> CreateAuthenticatedClientAsync()
    {
        var tokens = await LoginAsync(await CreateConfirmedUserAsync());
        var client = CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokens.AccessToken);
        return client;
    }

    protected override IHost CreateHost(IHostBuilder builder)
    {
        var host = base.CreateHost(builder);
        using var scope = host.Services.CreateScope();
        // Таблицы создаёт каждый контекст отдельно: EnsureCreated второго контекста увидел бы уже созданные таблицы
        // первого и ничего не сделал бы, поэтому вызываем создание таблиц напрямую.
        var sp = scope.ServiceProvider;
        foreach (DbContext context in new DbContext[]
                 {
                     sp.GetRequiredService<AccountsDbContext>()
                 })
            context.GetService<IRelationalDatabaseCreator>().CreateTables();
        return host;
    } 

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            _conn.Dispose();
            _newsKey.Dispose();
            _tasksKey.Dispose();
        }
    }

    public record LoginTokens(string AccessToken, string RefreshToken);

    /// <summary>Заглушка вызова отдельного сервиса при удалении аккаунта.</summary>
    public abstract class FakePurger(string module) : IUserDataPurger
    {
        public string Module => module;
        public List<string> Purged { get; } = [];
        public bool Fail { get; set; }

        public Task PurgeAsync(string userId, CancellationToken ct)
        {
            if (Fail) throw new HttpRequestException($"сервис {module} недоступен");
            Purged.Add(userId);
            return Task.CompletedTask;
        }
    }

    public sealed class FakeNewsPurger(string module) : FakePurger(module);

    public sealed class FakeTasksPurger(string module) : FakePurger(module);

    private sealed class LoopbackStartupFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((ctx, nextMiddleware) =>
            {
                ctx.Connection.RemoteIpAddress ??= IPAddress.Loopback;
                return nextMiddleware();
            });
            next(app);
        };
    }

    public class FakeChatDataCleaner : IChatDataCleaner
    {
        public int Calls { get; private set; }
        public bool Result { get; set; } = true;

        public Task<bool> DeleteAllAsync(CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(Result);
        }
    }

    public class CapturingEmailSender : IEmailSender<ApplicationUser>
    {
        public System.Collections.Concurrent.ConcurrentDictionary<string, string> ResetCodes { get; } = new();

        public Task SendConfirmationLinkAsync(ApplicationUser user, string email, string link) => Task.CompletedTask;
        public Task SendPasswordResetLinkAsync(ApplicationUser user, string email, string link) => Task.CompletedTask;

        public Task SendPasswordResetCodeAsync(ApplicationUser user, string email, string code)
        {
            ResetCodes[email] = System.Net.WebUtility.HtmlDecode(code);   // код приходит закодированным для HTML
            return Task.CompletedTask;
        }
    }
}
