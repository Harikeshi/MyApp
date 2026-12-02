using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using MyApp.Application.Common;
using MyApp.Application.Todos;

namespace MyApp.Tasks.Tests;

/// <summary>Сервис задач как отдельный процесс: вход по JWT аккаунтов, служебные адреса, собственные ключи.</summary>
public class TasksServiceSecurityTests(TasksApiFactory factory) : IClassFixture<TasksApiFactory>
{
    [Fact]
    public async Task Health_is_open_and_the_service_is_ready()
    {
        var client = factory.CreateClient();

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/ready")).StatusCode);
    }

    [Fact]
    public async Task Tokens_that_are_not_for_tasks_are_rejected()
    {
        using var foreign = factory.NewKey();

        // другой адресат (токен для новостей, чатов или основного приложения)
        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.ClientFor(factory.Token(audience: "cupboard-news")).GetAsync("/todos")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.ClientFor(factory.Token(audience: "cupboard-main")).GetAsync("/todos")).StatusCode);
        // чужой издатель
        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.ClientFor(factory.Token(issuer: "someone-else")).GetAsync("/todos")).StatusCode);
        // подпись чужим ключом
        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.ClientFor(factory.Token(key: foreign)).GetAsync("/todos")).StatusCode);
    }

    [Fact]
    public async Task A_service_token_without_a_session_is_not_a_user_token()
    {
        var token = factory.Token(userId: "service:cupboard-accounts", withSession: false, scope: "tasks:purge", onBehalfOf: "user-1");

        Assert.Equal(HttpStatusCode.Forbidden, (await factory.ClientFor(token).GetAsync("/todos")).StatusCode);
    }

    // ---------- служебный адрес удаления данных пользователя ----------

    private static Task<HttpResponseMessage> PurgeAsync(HttpClient client, string userId) =>
        client.PostAsync($"/internal/users/{userId}/purge", null);

    [Fact]
    public async Task Purge_removes_everything_of_exactly_that_user_and_unassigns_his_tasks_in_other_projects()
    {
        var victim = await factory.CreateAuthenticatedClientAsync();
        var other = await factory.CreateAuthenticatedClientAsync();
        var victimId = factory.Directory.Users.Keys.Reverse().Skip(1).First();   // id создан раньше, чем у other
        var otherId = factory.Directory.Users.Keys.Last();

        await victim.PostAsJsonAsync("/todos", new { title = "моя" });
        await victim.PostAsJsonAsync("/notes", new { title = "заметка", tag = "task", content = "text" });
        var theirs = await other.PostAsJsonAsync("/todos", new { title = "чужая" });
        Assert.Equal(HttpStatusCode.Created, theirs.StatusCode);

        // у «чужого» проекта участник victim, и в нём есть задача, назначенная на victim
        var project = (await (await other.PostAsJsonAsync("/projects", new { name = "Чужой проект", memberIds = new[] { victimId } }))
            .Content.ReadFromJsonAsync<ProjectResponse>(TestJson.Options))!;
        await other.PostAsJsonAsync("/todos", new { title = "для жертвы", projectId = project.Id, assigneeId = victimId });

        var service = factory.ClientFor(factory.Token("service:cupboard-accounts", withSession: false, scope: "tasks:purge", onBehalfOf: victimId));
        Assert.Equal(HttpStatusCode.NoContent, (await PurgeAsync(service, victimId)).StatusCode);

        var left = await other.GetFromJsonAsync<PagedResult<TodoResponse>>("/todos", TestJson.Options);
        Assert.Contains(left!.Items, t => t.Title == "чужая");
        Assert.Null(Assert.Single(left.Items, t => t.Title == "для жертвы").AssigneeId);
        Assert.Empty((await victim.GetFromJsonAsync<List<JsonElement>>("/notes", TestJson.Options))!);
        Assert.NotEqual(victimId, otherId);
    }

    [Fact]
    public async Task Purge_refuses_user_tokens_other_users_and_other_scopes()
    {
        Assert.Equal(HttpStatusCode.Forbidden, (await PurgeAsync(factory.ClientFor(factory.Token("u1")), "u1")).StatusCode);

        var forOther = factory.Token("service:cupboard-accounts", withSession: false, scope: "tasks:purge", onBehalfOf: "someone-else");
        Assert.Equal(HttpStatusCode.Forbidden, (await PurgeAsync(factory.ClientFor(forOther), "u1")).StatusCode);

        var wrongScope = factory.Token("service:cupboard-accounts", withSession: false, scope: "news:purge", onBehalfOf: "u1");
        Assert.Equal(HttpStatusCode.Forbidden, (await PurgeAsync(factory.ClientFor(wrongScope), "u1")).StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await PurgeAsync(factory.CreateClient(), "u1")).StatusCode);
    }

    [Fact]
    public async Task Service_publishes_its_own_public_keys_without_the_private_part()
    {
        var client = factory.CreateClient();

        var key = (await client.GetFromJsonAsync<JsonElement>("/.well-known/jwks.json")).GetProperty("keys")[0];
        Assert.Equal("EC", key.GetProperty("kty").GetString());
        Assert.False(key.TryGetProperty("d", out _));

        var doc = await client.GetFromJsonAsync<JsonElement>("/.well-known/openid-configuration");
        Assert.Equal("cupboard-tasks", doc.GetProperty("issuer").GetString());
    }
}
