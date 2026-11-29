using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace MyApp.Infrastructure.Auth;

/// <summary>
/// Токены, которыми сервисы доверяют друг другу (а не пользователю). Отличаются от токенов пользователя:
///  * token_use = service и узкий scope (одно действие, например users:names или news:purge);
///  * нет sid (id сессии): токен пользователя ВСЕГДА содержит sid, токен сервиса никогда, поэтому один не принимается
///    вместо другого (пользовательские эндпоинты требуют sid, служебные требуют scope);
///  * живёт одну минуту.
/// Подписывает тот сервис, который вызывает: у каждого сервиса свой приватный ключ, чужой ключ у него не лежит.
/// </summary>
public sealed class ServiceTokenFactory(SigningKeyStore keys, IOptions<AuthOptions> options, TimeProvider clock)
{
    public const string TokenUse = "service";
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(1);

    private static readonly JsonWebTokenHandler Handler = new();

    /// <param name="audience">Кому адресован токен (cupboard-main, cupboard-news...). Другой сервис его не примет.</param>
    /// <param name="scope">Что разрешено: одно действие.</param>
    /// <param name="onBehalfOfUserId">Если действие касается одного пользователя (например, удаление его данных), его id кладётся в токен.</param>
    public string Create(string audience, string scope, string? onBehalfOfUserId = null)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var issuer = options.Value.Issuer;

        var claims = new Dictionary<string, object>
        {
            ["sub"] = $"service:{issuer}",
            ["jti"] = Guid.NewGuid().ToString("N"),
            ["token_use"] = TokenUse,
            ["scope"] = scope,
            ["aud"] = audience
        };
        if (onBehalfOfUserId is not null) claims["user"] = onBehalfOfUserId;

        return Handler.CreateToken(new SecurityTokenDescriptor
        {
            Issuer = issuer,
            IssuedAt = now,
            NotBefore = now,
            Expires = now.Add(Lifetime),
            SigningCredentials = keys.Signing,
            Claims = claims
        });
    }
}

public static class TrustedJwtExtensions
{
    /// <summary>
    /// Принимать токены ДРУГОГО сервиса: подпись проверяется по его открытым ключам (JWKS), которые забираются по адресу
    /// metadataAddress. Проверяются издатель, адресат, срок и алгоритм (строго ES256). Приватного ключа того сервиса здесь нет.
    /// </summary>
    public static AuthenticationBuilder AddTrustedJwt(
        this AuthenticationBuilder builder, string scheme, string issuer, string audience, string metadataAddress) =>
        builder.AddJwtBearer(scheme, o =>
        {
            o.MetadataAddress = metadataAddress;

            // по http допустимо только внутри сервера (localhost)
            o.RequireHttpsMetadata = !metadataAddress.StartsWith("http://", StringComparison.OrdinalIgnoreCase);
            o.MapInboundClaims = true;

            // ключи кэшируются; неизвестный kid (ротация) вызывает перезагрузку, но не чаще раза в минуту
            o.AutomaticRefreshInterval = TimeSpan.FromHours(1);
            o.RefreshInterval = TimeSpan.FromMinutes(1);

            o.TokenValidationParameters = new TokenValidationParameters
            {
                ValidateIssuer = true,
                ValidIssuer = issuer,
                ValidateAudience = true,
                ValidAudience = audience,
                ValidateLifetime = true,
                RequireExpirationTime = true,
                ClockSkew = TimeSpan.FromSeconds(30),
                RequireSignedTokens = true,
                ValidateIssuerSigningKey = true,
                ValidAlgorithms = [SecurityAlgorithms.EcdsaSha256]
            };
        });
}
