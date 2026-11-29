using System.Net;
using System.Net.Http.Json;

namespace MyApp.Tests;

public class SecurityTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    [Fact]
    public async Task Responses_carry_browser_protection_headers()
    {
        var response = await factory.CreateClient().GetAsync("/health");

        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("DENY", response.Headers.GetValues("X-Frame-Options").Single());
        Assert.True(response.Headers.Contains("Referrer-Policy"));
        Assert.True(response.Headers.Contains("Permissions-Policy"));
        Assert.False(response.Headers.Contains("Strict-Transport-Security"));   // по обычному HTTP HSTS не отправляется
    }

    [Fact]
    public async Task Page_gets_csp_in_report_only_mode_by_default()
    {
        var response = await factory.CreateClient().GetAsync("/");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var csp = response.Headers.GetValues("Content-Security-Policy-Report-Only").Single();
        Assert.Contains("frame-ancestors 'none'", csp);
        Assert.Contains("script-src 'self' https://challenges.cloudflare.com", csp);
        Assert.False(response.Headers.Contains("Content-Security-Policy"));
    }

    [Fact]
    public async Task Api_json_is_not_cached()
    {
        var client = await factory.CreateAuthenticatedClientAsync();

        var response = await client.GetAsync("/todos");

        Assert.True(response.Headers.CacheControl?.NoStore);
    }

    [Fact]
    public async Task Account_is_locked_after_repeated_wrong_passwords()
    {
        var email = await factory.CreateConfirmedUserAsync();
        var client = factory.CreateClient();

        for (var i = 0; i < 5; i++)
        {
            var wrong = await client.PostAsJsonAsync("/auth/login", new { email, password = "Wrong-password1!" });
            Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        }

        // даже верный пароль теперь не пускает: аккаунт заблокирован на время
        var right = await client.PostAsJsonAsync("/auth/login", new { email, password = ApiFactory.DefaultPassword });
        Assert.Equal(HttpStatusCode.Unauthorized, right.StatusCode);
    }

    [Fact]
    public async Task Short_password_is_rejected_on_registration()
    {
        var response = await factory.CreateClient().PostAsJsonAsync("/account/register",
            new { email = $"{Guid.NewGuid():N}@example.com", password = "Ab1!xyz", displayName = "Short" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }
}
