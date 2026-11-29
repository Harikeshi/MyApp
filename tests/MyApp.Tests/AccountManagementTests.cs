using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;

namespace MyApp.Tests;

// Смена имени и удаление аккаунта.
public class AccountManagementTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private record Profile(string Name, string Email);

    [Fact]
    public async Task Rename_updates_profile()
    {
        var client = await factory.CreateAuthenticatedClientAsync();
    
        var response = await client.PutAsJsonAsync("/account/name", new { displayName = "  Новое имя  " });
    
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Новое имя", (await response.Content.ReadFromJsonAsync<Profile>())!.Name);
    
        var me = await client.GetFromJsonAsync<Profile>("/me");
        Assert.Equal("Новое имя", me!.Name);
    }

    [Theory]
    [InlineData("a")]
    [InlineData("")]
    [InlineData("имя<script>")]
    public async Task Rename_rejects_invalid_name(string name)
    {
        var client = await factory.CreateAuthenticatedClientAsync();

        var response = await client.PutAsJsonAsync("/account/name", new { displayName = name });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Rename_requires_authentication()
    {
        var response = await factory.CreateClient().PutAsJsonAsync("/account/name", new { displayName = "Иван" });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Delete_with_wrong_password_returns_400_and_keeps_account()
    {
        var email = await factory.CreateConfirmedUserAsync();
        var client = await AuthenticatedAsync(email);
        var callsBefore = factory.ChatCleaner.Calls;

        var response = await client.PostAsJsonAsync("/account/delete", new { password = "wrong-password" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(callsBefore, factory.ChatCleaner.Calls);   // чаты не трогали
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/me")).StatusCode);
    }

    [Fact]
    public async Task Delete_with_correct_password_removes_account_and_chat_data()
    {
        var email = await factory.CreateConfirmedUserAsync();
        var client = await AuthenticatedAsync(email);
        var callsBefore = factory.ChatCleaner.Calls;

        var response = await client.PostAsJsonAsync("/account/delete", new { password = ApiFactory.DefaultPassword });

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(callsBefore + 1, factory.ChatCleaner.Calls);

        var login = await factory.CreateClient().PostAsJsonAsync("/auth/login",
            new { email, password = ApiFactory.DefaultPassword });
        Assert.Equal(HttpStatusCode.Unauthorized, login.StatusCode);
    }

    [Fact]
    public async Task Delete_is_aborted_when_chat_data_cannot_be_removed()
    {
        var email = await factory.CreateConfirmedUserAsync();
        var client = await AuthenticatedAsync(email);
        factory.ChatCleaner.Result = false;
        try
        {
            var response = await client.PostAsJsonAsync("/account/delete", new { password = ApiFactory.DefaultPassword });

            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/me")).StatusCode);   // аккаунт цел
        }
        finally
        {
            factory.ChatCleaner.Result = true;
        }
    }

    private async Task<HttpClient> AuthenticatedAsync(string email)
    {
        var tokens = await factory.LoginAsync(email);
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokens.AccessToken);
        return client;
    }

    [Fact]
    public async Task Delete_account_removes_data_of_every_module_and_unassigns_tasks_of_others()
    {
        var alice = await factory.CreateAuthenticatedClientAsync();
        var bob = await factory.CreateAuthenticatedClientAsync();
        var bobId = (await (await bob.PostAsJsonAsync("/todos", new { title = "id" }))
            .Content.ReadFromJsonAsync<MyApp.Application.Todos.TodoResponse>(TestJson.Options))!.OwnerId;

        // у Алисы: личная задача, проект с Бобом и задача Боба в нём, заметка с картинкой
        await alice.PostAsJsonAsync("/todos", new { title = "моя" });
        var project = (await (await alice.PostAsJsonAsync("/projects", new { name = "П", memberIds = new[] { bobId } }))
            .Content.ReadFromJsonAsync<MyApp.Application.Todos.ProjectResponse>(TestJson.Options))!;
        await bob.PostAsJsonAsync("/todos", new { title = "в проекте Алисы", projectId = project.Id });
        await alice.PostAsJsonAsync("/notes", new { title = "заметка", tag = "task", content = "text" });

        // у Боба: задача, назначенная на Алису в проекте Боба, после удаления Алисы остаётся без исполнителя
        var bobProject = (await (await bob.PostAsJsonAsync("/projects",
                new { name = "Бобов", memberIds = new[] { (await GetUserIdAsync(alice)) } }))
            .Content.ReadFromJsonAsync<MyApp.Application.Todos.ProjectResponse>(TestJson.Options))!;
        var assigned = (await (await bob.PostAsJsonAsync("/todos",
                new { title = "для Алисы", projectId = bobProject.Id, assigneeId = await GetUserIdAsync(alice) }))
            .Content.ReadFromJsonAsync<MyApp.Application.Todos.TodoResponse>(TestJson.Options))!;
        Assert.NotNull(assigned.AssigneeId);

        var delete = await alice.PostAsJsonAsync("/account/delete", new { password = ApiFactory.DefaultPassword });
        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);

        // проект Алисы и задачи в нём исчезли, у Боба остались только его задачи, назначение на Алису снято
        var bobTodos = (await bob.GetFromJsonAsync<MyApp.Application.Common.PagedResult<MyApp.Application.Todos.TodoResponse>>(
            "/todos", TestJson.Options))!;
        Assert.DoesNotContain(bobTodos.Items, t => t.ProjectId == project.Id);
        Assert.Null(Assert.Single(bobTodos.Items, t => t.Title == "для Алисы").AssigneeId);
        // Assert.Empty((await bob.GetFromJsonAsync<List<MyApp.Application.Todos.ProjectResponse>>("/projects", TestJson.Options))!
        //     .Where(p => p.Id == project.Id));
        var projects = await bob.GetFromJsonAsync<List<MyApp.Application.Todos.ProjectResponse>>(
            "/projects",
            TestJson.Options);

        Assert.DoesNotContain(projects!, p => p.Id == project.Id);
    }

    private static async Task<string> GetUserIdAsync(HttpClient client) =>
        (await (await client.PostAsJsonAsync("/todos", new { title = "id-probe" }))
            .Content.ReadFromJsonAsync<MyApp.Application.Todos.TodoResponse>(TestJson.Options))!.OwnerId;
}
