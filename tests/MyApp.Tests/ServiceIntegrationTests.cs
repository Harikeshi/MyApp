using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using MyApp.Infrastructure.Auth;

namespace MyApp.Tests;

/// <summary>
/// Связь основного приложения с сервисом новостей (docs/NEWS_SERVICE.md): служебные вызовы в обе стороны.
/// Сам сервис новостей в этих тестах не запущен: его открытые ключи и вызовы подменены (см. ApiFactory).
/// </summary>
public class ServiceIntegrationTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private static async Task<HttpResponseMessage> PostNamesAsync(HttpClient client, string? token, params string[] ids)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/internal/users/names") { Content = JsonContent.Create(new { ids }) };
        if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await client.SendAsync(request);
    }

    private async Task<string> UserIdAsync(HttpClient authenticated) =>
        (await authenticated.GetFromJsonAsync<JsonElement>("/me")).GetProperty("id").GetString()!;

    [Fact]
    public async Task Names_are_given_to_a_service_token_from_news()
    {
        var user = await factory.CreateAuthenticatedClientAsync();
        var id = await UserIdAsync(user);

        var response = await PostNamesAsync(factory.CreateClient(), factory.CreateNewsServiceToken(), id, "no-such-user");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var names = await response.Content.ReadFromJsonAsync<Dictionary<string, string>>();
        Assert.Equal("Test User", names![id]);
        Assert.False(names.ContainsKey("no-such-user"));          // несуществующих в ответе нет
    }

    [Fact]
    public async Task Names_endpoint_refuses_everyone_else()
    {
        var client = factory.CreateClient();
        var user = await factory.CreateAuthenticatedClientAsync();
        var userToken = user.DefaultRequestHeaders.Authorization!.Parameter;

        // без токена
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostNamesAsync(client, null, "x")).StatusCode);
        // токен обычного пользователя: подписан ключом аккаунтов, а не ключом новостей
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostNamesAsync(client, userToken, "x")).StatusCode);
        // подпись новостей верна, но право другое
        Assert.Equal(HttpStatusCode.Forbidden, (await PostNamesAsync(client, factory.CreateNewsServiceToken(scope: "news:purge"), "x")).StatusCode);
        // не служебный токен
        Assert.Equal(HttpStatusCode.Forbidden, (await PostNamesAsync(client, factory.CreateNewsServiceToken(tokenUse: "user"), "x")).StatusCode);
        // выдан не нам
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostNamesAsync(client, factory.CreateNewsServiceToken(audience: "cupboard-chat"), "x")).StatusCode);
    }

    [Fact]
    public async Task A_news_service_token_is_not_a_user_token()
    {
        // служебный токен новостей не открывает обычные адреса приложения
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", factory.CreateNewsServiceToken());

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/me")).StatusCode);
    }

    [Fact]
    public void Service_tokens_are_narrow_short_lived_and_have_no_session()
    {
        var tokens = factory.Services.GetRequiredService<ServiceTokenFactory>();

        var jwt = new JsonWebTokenHandler().ReadJsonWebToken(tokens.Create("cupboard-news", "news:purge", onBehalfOfUserId: "user-42"));

        Assert.Equal("ES256", jwt.Alg);
        Assert.Equal("cupboard-accounts", jwt.Issuer);
        Assert.Equal(new[] { "cupboard-news" }, jwt.Audiences);
        Assert.Equal("service", jwt.GetClaim("token_use").Value);
        Assert.Equal("news:purge", jwt.GetClaim("scope").Value);
        Assert.Equal("user-42", jwt.GetClaim("user").Value);
        Assert.DoesNotContain(jwt.Claims, c => c.Type == "sid");                // это не сессия пользователя
        Assert.Equal(TimeSpan.FromMinutes(1), jwt.ValidTo - jwt.ValidFrom);
    }

    [Fact]
    public async Task Delete_account_clears_news_data_and_is_aborted_when_the_news_service_fails()
    {
        var email = await factory.CreateConfirmedUserAsync();
        var tokens = await factory.LoginAsync(email);
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokens.AccessToken);
        var id = await UserIdAsync(client);

        // сервис новостей недоступен: аккаунт НЕ удаляется
        factory.NewsPurger.Fail = true;
        try
        {
            var failed = await client.PostAsJsonAsync("/account/delete", new { password = ApiFactory.DefaultPassword });
            Assert.Equal(HttpStatusCode.ServiceUnavailable, failed.StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/me")).StatusCode);
        }
        finally
        {
            factory.NewsPurger.Fail = false;
        }

        // сервис ответил: данные новостей очищены, аккаунт удалён
        var deleted = await client.PostAsJsonAsync("/account/delete", new { password = ApiFactory.DefaultPassword });
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Contains(id, factory.NewsPurger.Purged);
    }
}
