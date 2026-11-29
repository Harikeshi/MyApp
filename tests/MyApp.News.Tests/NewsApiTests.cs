using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using MyApp.Application.News;

namespace MyApp.News.Tests;

/// <summary>Сервис новостей как отдельный процесс: вход по JWT аккаунтов, служебные адреса, собственные ключи.</summary>
public class NewsApiTests(NewsApiFactory factory) : IClassFixture<NewsApiFactory>
{
    [Fact]
    public async Task Health_is_open_and_the_service_is_ready()
    {
        var client = factory.CreateClient();

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/ready")).StatusCode);
    }

    [Fact]
    public async Task News_requires_a_token()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.CreateClient().GetAsync("/news")).StatusCode);
    }

    [Fact]
    public async Task A_valid_user_token_reads_the_feed()
    {
        var client = factory.ClientFor(factory.Token());
        await factory.AddNewsItemAsync("Первая");

        var page = await client.GetFromJsonAsync<JsonElement>("/news");

        Assert.Contains(page.GetProperty("items").EnumerateArray(), i => i.GetProperty("title").GetString() == "Первая");
    }

    [Fact]
    public async Task Tokens_that_are_not_for_news_are_rejected()
    {
        using var foreign = factory.NewKey();

        // другой адресат (токен для основного приложения или чатов)
        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.ClientFor(factory.Token(audience: "cupboard-main")).GetAsync("/news")).StatusCode);
        // чужой издатель
        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.ClientFor(factory.Token(issuer: "someone-else")).GetAsync("/news")).StatusCode);
        // подпись чужим ключом
        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.ClientFor(factory.Token(key: foreign)).GetAsync("/news")).StatusCode);
    }

    [Fact]
    public async Task A_service_token_without_a_session_is_not_a_user_token()
    {
        // даже с верной подписью и адресатом: пользовательские адреса требуют токен пользователя (в нём есть sid)
        var token = factory.Token(userId: "service:cupboard-accounts", withSession: false, scope: "news:purge", onBehalfOf: "user-1");

        Assert.Equal(HttpStatusCode.Forbidden, (await factory.ClientFor(token).GetAsync("/news")).StatusCode);
    }

    [Fact]
    public async Task Comments_show_names_from_the_accounts_service_and_the_owner_can_delete()
    {
        factory.Names.Known["user-7"] = "Алиса";
        var newsId = await factory.AddNewsItemAsync();
        var client = factory.ClientFor(factory.Token("user-7"));

        var created = await client.PostAsJsonAsync($"/news/{newsId}/comments", new { text = "Первый!" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        var comments = await client.GetFromJsonAsync<List<CommentResponse>>($"/news/{newsId}/comments", new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var mine = Assert.Single(comments!);
        Assert.Equal("Алиса", mine.UserName);
        Assert.True(mine.IsMine);

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/news/comments/{mine.Id}")).StatusCode);
    }

    [Fact]
    public async Task Unknown_authors_are_shown_as_an_ordinary_user_when_names_are_unavailable()
    {
        var newsId = await factory.AddNewsItemAsync();
        var client = factory.ClientFor(factory.Token("user-without-name"));
        await client.PostAsJsonAsync($"/news/{newsId}/comments", new { text = "без имени" });

        var comments = await client.GetFromJsonAsync<List<CommentResponse>>($"/news/{newsId}/comments", new JsonSerializerOptions(JsonSerializerDefaults.Web));

        Assert.Equal("Пользователь", Assert.Single(comments!, c => c.Text == "без имени").UserName);
    }

    // ---------- служебный адрес удаления данных пользователя ----------

    private static Task<HttpResponseMessage> PurgeAsync(HttpClient client, string userId) =>
        client.PostAsync($"/internal/users/{userId}/purge", null);

    [Fact]
    public async Task Purge_removes_the_comments_of_exactly_that_user()
    {
        var newsId = await factory.AddNewsItemAsync();
        await factory.ClientFor(factory.Token("victim")).PostAsJsonAsync($"/news/{newsId}/comments", new { text = "мой" });
        await factory.ClientFor(factory.Token("bystander")).PostAsJsonAsync($"/news/{newsId}/comments", new { text = "чужой" });

        var service = factory.ClientFor(factory.Token("service:cupboard-accounts", withSession: false, scope: "news:purge", onBehalfOf: "victim"));
        Assert.Equal(HttpStatusCode.NoContent, (await PurgeAsync(service, "victim")).StatusCode);

        Assert.Equal(0, await factory.CommentCountAsync("victim"));
        Assert.Equal(1, await factory.CommentCountAsync("bystander"));
    }

    [Fact]
    public async Task Purge_refuses_user_tokens_other_users_and_other_scopes()
    {
        // обычный пользователь не может чистить даже свои данные этим адресом
        Assert.Equal(HttpStatusCode.Forbidden, (await PurgeAsync(factory.ClientFor(factory.Token("u1")), "u1")).StatusCode);

        // служебный токен выдан на другого пользователя
        var forOther = factory.Token("service:cupboard-accounts", withSession: false, scope: "news:purge", onBehalfOf: "someone-else");
        Assert.Equal(HttpStatusCode.Forbidden, (await PurgeAsync(factory.ClientFor(forOther), "u1")).StatusCode);

        // другое право
        var wrongScope = factory.Token("service:cupboard-accounts", withSession: false, scope: "users:names", onBehalfOf: "u1");
        Assert.Equal(HttpStatusCode.Forbidden, (await PurgeAsync(factory.ClientFor(wrongScope), "u1")).StatusCode);

        // без токена
        Assert.Equal(HttpStatusCode.Unauthorized, (await PurgeAsync(factory.CreateClient(), "u1")).StatusCode);
    }

    // ---------- собственные ключи сервиса ----------

    [Fact]
    public async Task Service_publishes_its_own_public_keys_without_the_private_part()
    {
        var client = factory.CreateClient();

        var jwks = await client.GetFromJsonAsync<JsonElement>("/.well-known/jwks.json");
        var key = jwks.GetProperty("keys")[0];
        Assert.Equal("EC", key.GetProperty("kty").GetString());
        Assert.False(key.TryGetProperty("d", out _));

        var doc = await client.GetFromJsonAsync<JsonElement>("/.well-known/openid-configuration");
        Assert.Equal("cupboard-news", doc.GetProperty("issuer").GetString());
        Assert.EndsWith("/.well-known/jwks.json", doc.GetProperty("jwks_uri").GetString());
    }
}
