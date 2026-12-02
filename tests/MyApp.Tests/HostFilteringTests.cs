using System.Net;
using Microsoft.AspNetCore.Hosting;

namespace MyApp.Tests;

/// <summary>
/// Регрессия «Сессия истекла сразу после входа». На сервере AllowedHosts=sshch.online, а сервисы задач, новостей и чатов
/// берут ключи аккаунтов по http://127.0.0.1:&lt;порт&gt;/.well-known/... Раньше такой запрос получал 400 (Host не в списке),
/// сервисы не могли проверить ни один токен и отвечали 401, а клиент выбрасывал пользователя на страницу входа.
/// </summary>
public class HostFilteringTests(HostFilteringTests.Factory factory) : IClassFixture<HostFilteringTests.Factory>
{
    /// <summary>
    /// Приложение с AllowedHosts как на сервере. Своя фабрика, а не WithWebHostBuilder: тот поднимал бы новое приложение
    /// на каждый тест поверх той же базы SQLite в памяти, и создание таблиц падало бы («table already exists»).
    /// </summary>
    public sealed class Factory : ApiFactory
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseSetting("AllowedHosts", "sshch.online");
        }
    }

    private HttpClient ClientWithAllowedHosts() => factory.CreateClient();

    private static HttpRequestMessage Get(string path, string host)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Host = host;
        return request;
    }

    [Theory]
    [InlineData("127.0.0.1:5247")]
    [InlineData("localhost:5247")]
    [InlineData("[::1]:5247")]
    [InlineData("sshch.online")]
    public async Task Keys_are_served_to_services_on_this_server_and_to_the_site(string host)
    {
        var client = ClientWithAllowedHosts();

        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(Get("/.well-known/openid-configuration", host))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(Get("/.well-known/jwks.json", host))).StatusCode);
    }

    [Fact]
    public async Task Other_hosts_are_still_rejected()
    {
        var client = ClientWithAllowedHosts();

        Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(Get("/health", "evil.example"))).StatusCode);
    }
}
