using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace MyApp.AiChat.Tests;

/// <summary>Сервис чатов как отдельный процесс: вход по JWT аккаунтов, изоляция пользователей, служебное удаление данных.</summary>
public class AiChatServiceTests(AiChatApiFactory factory) : IClassFixture<AiChatApiFactory>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private record ChatResponse(Guid Id, string Title);

    private async Task<ChatResponse> CreateChatAsync(HttpClient client, string title = "чат")
    {
        var response = await client.PostAsJsonAsync("/api/chats", new { modelId = AiChatApiFactory.ModelId, title });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<ChatResponse>(Json))!;
    }

    [Fact]
    public async Task Health_is_open_and_the_service_is_ready()
    {
        var client = factory.CreateClient();

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/ready")).StatusCode);
    }

    [Fact]
    public async Task Without_a_token_the_api_is_closed()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.CreateClient().GetAsync("/api/models")).StatusCode);
    }

    [Fact]
    public async Task Tokens_that_are_not_for_chats_are_rejected()
    {
        using var foreign = factory.NewKey();

        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.ClientFor(factory.Token(audience: "cupboard-tasks")).GetAsync("/api/models")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.ClientFor(factory.Token(audience: "cupboard-main")).GetAsync("/api/models")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.ClientFor(factory.Token(issuer: "someone-else")).GetAsync("/api/models")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.ClientFor(factory.Token(key: foreign)).GetAsync("/api/models")).StatusCode);
    }

    [Fact]
    public async Task A_service_token_without_a_session_is_not_a_user_token()
    {
        var token = factory.Token(userId: "service:cupboard-accounts", withSession: false, scope: "chats:purge", onBehalfOf: "user-1");

        Assert.Equal(HttpStatusCode.Forbidden, (await factory.ClientFor(token).GetAsync("/api/models")).StatusCode);
    }

    [Fact]
    public async Task A_user_sees_only_own_chats()
    {
        var alice = factory.ClientFor(factory.Token(userId: "alice-" + Guid.NewGuid().ToString("N")));
        var bob = factory.ClientFor(factory.Token(userId: "bob-" + Guid.NewGuid().ToString("N")));

        var chat = await CreateChatAsync(alice, "секрет");

        Assert.Equal(HttpStatusCode.OK, (await alice.GetAsync($"/api/chats/{chat.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await bob.GetAsync($"/api/chats/{chat.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await bob.GetAsync($"/api/chats/{chat.Id}/messages")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await bob.DeleteAsync($"/api/chats/{chat.Id}")).StatusCode);

        var bobsList = await bob.GetFromJsonAsync<List<ChatResponse>>($"/api/chats/model/{AiChatApiFactory.ModelId}", Json);
        Assert.DoesNotContain(bobsList!, c => c.Id == chat.Id);
    }

    // ---------- служебный адрес удаления данных пользователя ----------

    [Fact]
    public async Task Purge_needs_the_accounts_service_token_for_exactly_that_user()
    {
        const string userId = "purge-guard";
        Task<HttpResponseMessage> Purge(string token) =>
            factory.ClientFor(token).PostAsync($"/internal/users/{userId}/purge", null);

        // токен пользователя (даже того самого)
        Assert.Equal(HttpStatusCode.Forbidden, (await Purge(factory.Token(userId))).StatusCode);
        // служебный, но с другим правом
        Assert.Equal(HttpStatusCode.Forbidden, (await Purge(factory.Token("service:x", withSession: false, scope: "tasks:purge", onBehalfOf: userId))).StatusCode);
        // служебный на другого пользователя
        Assert.Equal(HttpStatusCode.Forbidden, (await Purge(factory.Token("service:x", withSession: false, scope: "chats:purge", onBehalfOf: "someone-else"))).StatusCode);
        // для другого сервиса
        Assert.Equal(HttpStatusCode.Unauthorized, (await Purge(factory.Token("service:x", audience: "cupboard-tasks", withSession: false, scope: "chats:purge", onBehalfOf: userId))).StatusCode);
    }

    [Fact]
    public async Task Purge_removes_all_chats_of_that_user_and_only_his()
    {
        var victimId = "victim-" + Guid.NewGuid().ToString("N");
        var victim = factory.ClientFor(factory.Token(victimId));
        var other = factory.ClientFor(factory.Token("other-" + Guid.NewGuid().ToString("N")));

        var victimChat = await CreateChatAsync(victim);
        var otherChat = await CreateChatAsync(other);

        var token = factory.Token("service:cupboard-accounts", withSession: false, scope: "chats:purge", onBehalfOf: victimId);
        var purge = await factory.ClientFor(token).PostAsync($"/internal/users/{victimId}/purge", null);
        Assert.Equal(HttpStatusCode.NoContent, purge.StatusCode);

        Assert.Equal(HttpStatusCode.NotFound, (await victim.GetAsync($"/api/chats/{victimChat.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await other.GetAsync($"/api/chats/{otherChat.Id}")).StatusCode);

        // повтор безопасен
        Assert.Equal(HttpStatusCode.NoContent, (await factory.ClientFor(token).PostAsync($"/internal/users/{victimId}/purge", null)).StatusCode);
    }
}
