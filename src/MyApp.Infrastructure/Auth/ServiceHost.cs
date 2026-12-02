using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using MyApp.Application.Abstractions;

namespace MyApp.Infrastructure.Auth;

/// <summary>
/// Общая основа отдельных сервисов (новости, задачи): как они принимают токены пользователей, какой у них собственный ключ
/// и как публикуют его открытую часть. Один набор правил на все сервисы: что исправлено здесь, исправлено везде.
/// </summary>
public static class ServiceHostExtensions
{
    /// <param name="ownIssuer">Как сервис называет себя в своих служебных токенах (cupboard-news, cupboard-tasks).</param>
    /// <param name="audience">Для кого токены пользователя принимаются здесь (cupboard-news...). Токен, выданный «для другого», отвергается.</param>
    public static IServiceCollection AddServiceIdentity(
        this IServiceCollection services, IConfiguration cfg, IHostEnvironment env, string ownIssuer, string audience)
    {
        // ключи этого сервиса (для служебных токенов): ОТДЕЛЬНЫЙ ключ, не ключ аккаунтов
        services.AddOptions<AuthOptions>()
            .Configure(o => o.Issuer = ownIssuer)          // по умолчанию, если в настройках не задано иначе
            .BindConfiguration(AuthOptions.SectionName);
        services.AddSingleton<SigningKeyStore>();
        services.AddSingleton<ServiceTokenFactory>();

        // вход: токены пользователей выдаёт сервис аккаунтов, здесь они только проверяются по его открытым ключам
        var metadata = cfg["Trust:Accounts:MetadataAddress"];
        if (string.IsNullOrWhiteSpace(metadata))
        {
            // Закрыто по умолчанию: без адреса ключей сервис не запускается, а не принимает любые токены.
            if (!env.IsEnvironment("Testing"))
                throw new InvalidOperationException(
                    "Не задан Trust:Accounts:MetadataAddress: адрес /.well-known/openid-configuration сервиса аккаунтов (MyApp.Web), " +
                    "например Trust__Accounts__MetadataAddress=http://127.0.0.1:5247/.well-known/openid-configuration");
            metadata = "http://localhost/.well-known/openid-configuration";
        }

        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddTrustedJwt(
                JwtBearerDefaults.AuthenticationScheme,
                issuer: cfg["Trust:Accounts:Issuer"] ?? "cupboard-accounts",
                audience: audience,
                metadataAddress: metadata);

        // Обычные адреса: нужен токен ПОЛЬЗОВАТЕЛЯ. В нём всегда есть sid (id сессии); в служебном токене sid нет.
        services.AddAuthorization(o => o.DefaultPolicy = new AuthorizationPolicyBuilder()
            .RequireAuthenticatedUser()
            .RequireAssertion(ctx => HasSession(ctx.User) && !ctx.User.HasClaim("token_use", ServiceTokenFactory.TokenUse))
            .Build());

        services.AddHttpContextAccessor();
        services.AddScoped<ICurrentUser, ClaimsCurrentUser>();
        return services;
    }

    public static bool HasSession(ClaimsPrincipal user) =>
        user.HasClaim(c => c.Type == "sid" || c.Type == ClaimTypes.Sid);

    /// <summary>
    /// Открытые ключи ЭТОГО сервиса: по ним другие сервисы (аккаунты) проверяют его служебные токены. Публичные данные,
    /// приватной части в них нет.
    /// </summary>
    public static IEndpointRouteBuilder MapServiceKeys(this IEndpointRouteBuilder app)
    {
        app.MapGet("/.well-known/openid-configuration", (HttpContext http, IOptions<AuthOptions> options) =>
        {
            http.Response.Headers.CacheControl = "public, max-age=300";
            return Results.Json(new
            {
                issuer = options.Value.Issuer,
                jwks_uri = $"{http.Request.Scheme}://{http.Request.Host}/.well-known/jwks.json",
                id_token_signing_alg_values_supported = new[] { "ES256" }
            });
        });
        app.MapGet("/.well-known/jwks.json", (HttpContext http, SigningKeyStore keys) =>
        {
            http.Response.Headers.CacheControl = "public, max-age=300";
            return Results.Json(new { keys = keys.Jwks });
        });
        return app;
    }
}

/// <summary>Текущий пользователь из проверенного токена (sub). Один класс на все сервисы.</summary>
public sealed class ClaimsCurrentUser(IHttpContextAccessor accessor) : ICurrentUser
{
    public string Id =>
        accessor.HttpContext?.User.FindFirstValue(ClaimTypes.NameIdentifier)
        ?? accessor.HttpContext?.User.FindFirstValue("sub")
        ?? throw new InvalidOperationException("Нет текущего пользователя");
}

/// <summary>Где живёт сервис аккаунтов (MyApp.Web). Настройка Services:Accounts:BaseUrl.</summary>
public sealed class AccountsServiceOptions
{
    public string BaseUrl { get; set; } = "http://127.0.0.1:5247";
}
