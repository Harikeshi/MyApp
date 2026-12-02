using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using MyApp.Infrastructure.Auth;

namespace MyApp.Tests;

/// <summary>
/// Вход на JWT: что внутри токена, как его проверяет другой сервис (AiChat делает то же самое по JWKS),
/// что отвергается и как устроены refresh-токены. Описание схемы: docs/AUTH.md.
/// </summary>
public class JwtAuthTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private static readonly JsonWebTokenHandler Handler = new();

    [Fact]
    public async Task Access_token_is_an_es256_jwt_with_the_expected_claims()
    {
        var tokens = await factory.LoginAsync(await factory.CreateConfirmedUserAsync());

        var jwt = Handler.ReadJsonWebToken(tokens.AccessToken);

        Assert.Equal("ES256", jwt.Alg);
        Assert.False(string.IsNullOrEmpty(jwt.Kid));
        Assert.Equal("cupboard-accounts", jwt.Issuer);
        Assert.Contains("cupboard-main", jwt.Audiences);
        Assert.Contains("cupboard-chat", jwt.Audiences);
        Assert.Contains("cupboard-news", jwt.Audiences);
        Assert.Contains("cupboard-tasks", jwt.Audiences);
        Assert.False(string.IsNullOrEmpty(jwt.Subject));
        Assert.True(Guid.TryParse(jwt.GetClaim("sid").Value, out _));
        Assert.Equal(TimeSpan.FromMinutes(15), jwt.ValidTo - jwt.ValidFrom);
        Assert.DoesNotContain(jwt.Claims, c => c.Type is "email" or "name");   // личных данных в токене нет
    }

    [Fact]
    public async Task Jwks_publishes_only_public_keys_and_they_verify_our_tokens()
    {
        var tokens = await factory.LoginAsync(await factory.CreateConfirmedUserAsync());

        // ровно то, что делает AiChat: берёт ключи по адресу и проверяет подпись, issuer и audience
        var jwks = await factory.CreateClient().GetFromJsonAsync<JsonElement>("/.well-known/jwks.json");
        var key = jwks.GetProperty("keys")[0];
        Assert.Equal("EC", key.GetProperty("kty").GetString());
        Assert.Equal("P-256", key.GetProperty("crv").GetString());
        Assert.False(key.TryGetProperty("d", out _), "в JWKS не должно быть приватной части ключа");

        var ecdsa = ECDsa.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint
            {
                X = Base64UrlEncoder.DecodeBytes(key.GetProperty("x").GetString()!),
                Y = Base64UrlEncoder.DecodeBytes(key.GetProperty("y").GetString()!)
            }
        });

        var result = await Handler.ValidateTokenAsync(tokens.AccessToken, new TokenValidationParameters
        {
            ValidIssuer = "cupboard-accounts",
            ValidAudience = "cupboard-chat",
            IssuerSigningKey = new ECDsaSecurityKey(ecdsa) { KeyId = key.GetProperty("kid").GetString() },
            ValidAlgorithms = [SecurityAlgorithms.EcdsaSha256]
        });

        Assert.True(result.IsValid, result.Exception?.Message);
    }

    [Fact]
    public async Task Discovery_document_points_to_the_jwks()
    {
        var doc = await factory.CreateClient().GetFromJsonAsync<JsonElement>("/.well-known/openid-configuration");

        Assert.Equal("cupboard-accounts", doc.GetProperty("issuer").GetString());
        Assert.EndsWith("/.well-known/jwks.json", doc.GetProperty("jwks_uri").GetString());
    }

    [Fact]
    public async Task Token_signed_with_a_foreign_key_is_rejected()
    {
        using var foreign = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var forged = Handler.CreateToken(new SecurityTokenDescriptor
        {
            Issuer = "cupboard-accounts",
            Expires = DateTime.UtcNow.AddMinutes(5),
            SigningCredentials = new SigningCredentials(new ECDsaSecurityKey(foreign), SecurityAlgorithms.EcdsaSha256),
            Claims = new Dictionary<string, object> { ["sub"] = "someone", ["aud"] = new[] { "cupboard-main" } }
        });

        Assert.Equal(HttpStatusCode.Unauthorized, (await GetMeAsync(forged)).StatusCode);
    }

    [Fact]
    public async Task Token_for_another_service_is_rejected_even_with_a_valid_signature()
    {
        // настоящая подпись, но aud только у чата: MyApp такой токен не принимает
        var keys = factory.Services.GetRequiredService<SigningKeyStore>();
        var chatOnly = Handler.CreateToken(new SecurityTokenDescriptor
        {
            Issuer = "cupboard-accounts",
            Expires = DateTime.UtcNow.AddMinutes(5),
            SigningCredentials = keys.Signing,
            Claims = new Dictionary<string, object> { ["sub"] = "someone", ["aud"] = new[] { "cupboard-chat" } }
        });

        Assert.Equal(HttpStatusCode.Unauthorized, (await GetMeAsync(chatOnly)).StatusCode);
    }

    [Fact]
    public async Task Expired_token_and_foreign_issuer_are_rejected()
    {
        var keys = factory.Services.GetRequiredService<SigningKeyStore>();
        string Make(string issuer, DateTime expires) => Handler.CreateToken(new SecurityTokenDescriptor
        {
            Issuer = issuer,
            IssuedAt = expires.AddMinutes(-10),
            NotBefore = expires.AddMinutes(-10),
            Expires = expires,
            SigningCredentials = keys.Signing,
            Claims = new Dictionary<string, object> { ["sub"] = "someone", ["aud"] = new[] { "cupboard-main" } }
        });

        Assert.Equal(HttpStatusCode.Unauthorized, (await GetMeAsync(Make("cupboard-accounts", DateTime.UtcNow.AddMinutes(-5)))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await GetMeAsync(Make("someone-else", DateTime.UtcNow.AddMinutes(5)))).StatusCode);
    }

    [Fact]
    public async Task Unsigned_token_with_alg_none_is_rejected()
    {
        static string B64(string json) => Base64UrlEncoder.Encode(System.Text.Encoding.UTF8.GetBytes(json));
        var exp = DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeSeconds();
        var unsigned = $"{B64("{\"alg\":\"none\",\"typ\":\"JWT\"}")}.{B64($"{{\"sub\":\"x\",\"iss\":\"cupboard-accounts\",\"aud\":\"cupboard-main\",\"exp\":{exp}}}")}.";

        Assert.Equal(HttpStatusCode.Unauthorized, (await GetMeAsync(unsigned)).StatusCode);
    }

    [Fact]
    public async Task Old_identity_login_and_refresh_endpoints_are_closed()
    {
        var client = factory.CreateClient();

        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync("/login", new { email = "a@b.c", password = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync("/refresh", new { refreshToken = "x" })).StatusCode);
    }

    // ---------- refresh-токены ----------

    [Fact]
    public async Task Refresh_returns_a_new_pair_and_the_old_token_still_works_inside_the_grace_window()
    {
        var first = await factory.LoginAsync(await factory.CreateConfirmedUserAsync());

        var second = await RefreshAsync(factory.CreateClient(), first.RefreshToken);
        Assert.NotEqual(first.RefreshToken, second!.RefreshToken);
        Assert.NotEqual(first.AccessToken, second.AccessToken);
        Assert.Equal(HttpStatusCode.OK, (await GetMeAsync(second.AccessToken)).StatusCode);

        // две вкладки обновились одновременно: повтор в пределах окна не считается кражей
        Assert.NotNull(await RefreshAsync(factory.CreateClient(), first.RefreshToken));
    }

    [Fact]
    public async Task Reusing_a_spent_refresh_token_closes_the_whole_session()
    {
        using var strict = new StrictRefreshFactory();
        var tokens = await strict.LoginAsync(await strict.CreateConfirmedUserAsync());
        var client = strict.CreateClient();

        var next = await RefreshAsync(client, tokens.RefreshToken);
        Assert.NotNull(next);

        // старый токен предъявлен снова (его украли): отказ, и новый токен той же сессии тоже перестаёт работать
        Assert.Null(await RefreshAsync(client, tokens.RefreshToken));
        Assert.Null(await RefreshAsync(client, next!.RefreshToken));
    }

    [Fact]
    public async Task Changing_the_password_closes_existing_sessions()
    {
        var email = await factory.CreateConfirmedUserAsync();
        var tokens = await factory.LoginAsync(email);
        var client = factory.CreateClient();

        (await client.PostAsJsonAsync("/forgotPassword", new { email })).EnsureSuccessStatusCode();
        var reset = await client.PostAsJsonAsync("/resetPassword",
            new { email, resetCode = factory.Emails.ResetCodes[email], newPassword = "Brand-new1!pass" });
        Assert.Equal(HttpStatusCode.OK, reset.StatusCode);

        Assert.Null(await RefreshAsync(client, tokens.RefreshToken));   // штамп безопасности изменился
    }

    [Fact]
    public async Task Garbage_refresh_tokens_are_rejected()
    {
        var client = factory.CreateClient();

        Assert.Null(await RefreshAsync(client, "nonsense"));
        Assert.Null(await RefreshAsync(client, new string('x', 500)));
    }

    // ---------- браузер: refresh-токен в cookie ----------

    [Fact]
    public async Task Browser_login_puts_the_refresh_token_in_an_httponly_cookie_and_not_in_the_body()
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        var email = await factory.CreateConfirmedUserAsync();

        var response = await client.PostAsJsonAsync("/auth/login", new { email, password = ApiFactory.DefaultPassword });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(body.TryGetProperty("accessToken", out _));
        Assert.False(body.TryGetProperty("refreshToken", out _), "скриптам страницы refresh-токен не отдаётся");

        var cookie = response.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("cupboard_rt="));
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("path=/auth", cookie, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Cookie_refresh_requires_the_csrf_header_and_a_matching_origin()
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        var email = await factory.CreateConfirmedUserAsync();
        var login = await client.PostAsJsonAsync("/auth/login", new { email, password = ApiFactory.DefaultPassword });
        var cookie = login.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("cupboard_rt=")).Split(';')[0];

        HttpRequestMessage Request(Action<HttpRequestMessage>? tweak = null)
        {
            var r = new HttpRequestMessage(HttpMethod.Post, "/auth/refresh");
            r.Headers.TryAddWithoutValidation("Cookie", cookie);
            tweak?.Invoke(r);
            return r;
        }

        // без заголовка (так выглядит запрос с чужого сайта) отказ
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(Request())).StatusCode);

        // чужой Origin отказ
        var foreign = await client.SendAsync(Request(r =>
        {
            r.Headers.Add("X-Requested-With", "cupboard-web");
            r.Headers.Add("Origin", "https://evil.example");
        }));
        Assert.Equal(HttpStatusCode.Forbidden, foreign.StatusCode);

        // законный запрос страницы: токен доступа в теле, новая cookie в заголовке, refresh-токена в теле нет
        var ok = await client.SendAsync(Request(r => r.Headers.Add("X-Requested-With", "cupboard-web")));
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        var body = await ok.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(body.TryGetProperty("accessToken", out _));
        Assert.False(body.TryGetProperty("refreshToken", out _));
        Assert.Contains(ok.Headers.GetValues("Set-Cookie"), c => c.StartsWith("cupboard_rt="));
    }

    [Fact]
    public async Task Browser_logout_clears_the_cookie_and_closes_the_session()
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        var email = await factory.CreateConfirmedUserAsync();
        var login = await client.PostAsJsonAsync("/auth/login", new { email, password = ApiFactory.DefaultPassword });
        var cookie = login.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("cupboard_rt=")).Split(';')[0];

        var logout = new HttpRequestMessage(HttpMethod.Post, "/auth/logout");
        logout.Headers.TryAddWithoutValidation("Cookie", cookie);
        logout.Headers.Add("X-Requested-With", "cupboard-web");
        var response = await client.SendAsync(logout);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);

        var refresh = new HttpRequestMessage(HttpMethod.Post, "/auth/refresh");
        refresh.Headers.TryAddWithoutValidation("Cookie", cookie);
        refresh.Headers.Add("X-Requested-With", "cupboard-web");
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(refresh)).StatusCode);
    }

    // ---------- вспомогательное ----------

    private Task<HttpResponseMessage> GetMeAsync(string accessToken)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        return client.GetAsync("/me");
    }

    private static async Task<ApiFactory.LoginTokens?> RefreshAsync(HttpClient client, string refreshToken)
    {
        var response = await client.PostAsJsonAsync("/auth/refresh", new { refreshToken });
        return response.IsSuccessStatusCode
            ? await response.Content.ReadFromJsonAsync<ApiFactory.LoginTokens>()
            : null;
    }

    /// <summary>Окно гонки равно нулю: любое повторное использование refresh-токена считается кражей.</summary>
    private sealed class StrictRefreshFactory : ApiFactory
    {
        protected override void ConfigureWebHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseSetting("Auth:RefreshReuseGraceSeconds", "0");
        }
    }
}
