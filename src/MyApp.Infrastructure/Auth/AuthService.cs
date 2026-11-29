using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using MyApp.Application.Abstractions;
using MyApp.Infrastructure.Identity;
using MyApp.Infrastructure.Persistence;

namespace MyApp.Infrastructure.Auth;

/// <summary>
/// Вход, продление и выход.
///
/// Схема: токен доступа это короткий JWT (15 минут), по нему работает API. Рядом выдаётся одноразовый refresh-токен;
/// когда JWT истекает, клиент обменивает refresh-токен на новую пару. Старый refresh-токен после обмена «сгорает».
/// Если сгоревший токен предъявили снова, значит его украли (или скопировали): вся сессия закрывается.
/// </summary>
public sealed class AuthService(
    UserManager<ApplicationUser> users,
    SignInManager<ApplicationUser> signIn,
    AccountsDbContext db,
    SigningKeyStore keys,
    IOptions<AuthOptions> options,
    TimeProvider clock,
    ILogger<AuthService> log) : IAuthService
{
    private static readonly JsonWebTokenHandler Handler = new();

    // Хэш заведомо неверного пароля. Если пользователя с такой почтой нет, мы всё равно тратим время на проверку
    // хэша: иначе по скорости ответа можно было бы отличить «нет такой почты» от «неверный пароль».
    private static readonly ApplicationUser DummyUser = new();
    private static readonly string DummyHash =
        new PasswordHasher<ApplicationUser>().HashPassword(DummyUser, Guid.NewGuid().ToString("N"));

    private AuthOptions Opt => options.Value;
    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    public async Task<LoginResult> LoginAsync(string email, string password, CancellationToken ct)
    {
        var user = await users.FindByEmailAsync(email.Trim());
        if (user is null)
        {
            new PasswordHasher<ApplicationUser>().VerifyHashedPassword(DummyUser, DummyHash, password);
            return Fail(LoginFailure.InvalidCredentials);
        }

        if (await users.IsLockedOutAsync(user))
            return Fail(LoginFailure.LockedOut);

        if (!await users.CheckPasswordAsync(user, password))
        {
            await users.AccessFailedAsync(user);          // считает неудачи; после лимита включает блокировку
            return Fail(LoginFailure.InvalidCredentials);
        }
        await users.ResetAccessFailedCountAsync(user);

        // Подтверждение почты проверяем ПОСЛЕ пароля: иначе любой мог бы узнать, что почта зарегистрирована
        // и не подтверждена, не зная пароля.
        if (!await signIn.CanSignInAsync(user))
            return Fail(LoginFailure.NotConfirmed);

        await DeleteOldTokensAsync(user.Id, ct);

        var now = Now;
        var tokens = await IssueAsync(user, Guid.NewGuid(), now, ct);
        return new LoginResult(tokens, null);
    }

    public async Task<AuthTokens?> RefreshAsync(string refreshToken, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(refreshToken) || refreshToken.Length > 200)
            return null;

        var now = Now;
        var hash = Hash(refreshToken);
        var row = await db.RefreshTokens.FirstOrDefaultAsync(t => t.TokenHash == hash, ct);

        if (row is null || row.RevokedAt is not null) return null;
        if (now >= row.ExpiresAt || now >= row.SessionStartedAt.AddDays(Opt.SessionMaxDays)) return null;

        // Токен уже обменивали. В пределах нескольких секунд это нормально (две вкладки обновились разом),
        // позже это повторное использование: сессию закрываем целиком, чтобы вор и хозяин одинаково потеряли доступ.
        if (row.UsedAt is { } usedAt && now - usedAt >= TimeSpan.FromSeconds(Opt.RefreshReuseGraceSeconds))
        {
            await RevokeSessionAsync(row.SessionId, now, ct);
            log.LogWarning(
                "Повторное использование refresh-токена: сессия {SessionId} пользователя {UserId} закрыта",
                row.SessionId, row.UserId);
            return null;
        }

        var user = await users.FindByIdAsync(row.UserId);
        if (user is null
            || await users.IsLockedOutAsync(user)
            || !await signIn.CanSignInAsync(user)
            || !string.Equals(await users.GetSecurityStampAsync(user), row.SecurityStamp, StringComparison.Ordinal))
        {
            // заблокировали, пароль сменили или аккаунт удалён: токены этой сессии больше не нужны
            await RevokeSessionAsync(row.SessionId, now, ct);
            return null;
        }

        row.UsedAt ??= now;
        return await IssueAsync(user, row.SessionId, row.SessionStartedAt, ct);   // SaveChanges внутри сохранит и UsedAt
    }

    public async Task LogoutAsync(string? refreshToken, Guid? sessionId, CancellationToken ct)
    {
        var now = Now;

        if (sessionId is Guid fromAccessToken)
            await RevokeSessionAsync(fromAccessToken, now, ct);

        if (!string.IsNullOrEmpty(refreshToken) && refreshToken.Length <= 200)
        {
            var hash = Hash(refreshToken);
            var session = await db.RefreshTokens
                .Where(t => t.TokenHash == hash)
                .Select(t => (Guid?)t.SessionId)
                .FirstOrDefaultAsync(ct);
            if (session is Guid id)
                await RevokeSessionAsync(id, now, ct);
        }
    }

    // ---------- выдача ----------

    private async Task<AuthTokens> IssueAsync(ApplicationUser user, Guid sessionId, DateTime sessionStartedAt, CancellationToken ct)
    {
        var now = Now;

        // refresh-токен: 32 случайных байта; клиенту уходит сам токен, в базу только его хэш
        var refresh = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(32));
        var expires = Min(now.AddDays(Opt.RefreshTokenDays), sessionStartedAt.AddDays(Opt.SessionMaxDays));

        db.RefreshTokens.Add(new RefreshToken
        {
            UserId = user.Id,
            SessionId = sessionId,
            TokenHash = Hash(refresh),
            SecurityStamp = await users.GetSecurityStampAsync(user),
            SessionStartedAt = sessionStartedAt,
            CreatedAt = now,
            ExpiresAt = expires
        });
        await db.SaveChangesAsync(ct);

        return new AuthTokens(CreateAccessToken(user.Id, sessionId, now), refresh, Opt.AccessTokenMinutes * 60, expires);
    }

    /// <summary>
    /// JWT подписывается приватным ключом (ES256). Внутри только то, что нужно сервисам: кто (sub), какая сессия (sid),
    /// кем выдан (iss), для кого (aud), срок (exp). Почты и имени в токене нет: токен видят браузер, логи и прокси.
    /// </summary>
    private string CreateAccessToken(string userId, Guid sessionId, DateTime now) =>
        Handler.CreateToken(new SecurityTokenDescriptor
        {
            Issuer = Opt.Issuer,
            IssuedAt = now,
            NotBefore = now,
            Expires = now.AddMinutes(Opt.AccessTokenMinutes),
            SigningCredentials = keys.Signing,
            Claims = new Dictionary<string, object>
            {
                ["sub"] = userId,
                ["sid"] = sessionId.ToString(),
                ["jti"] = Guid.NewGuid().ToString("N"),
                ["aud"] = Opt.Audiences
            }
        });

    // ---------- вспомогательное ----------

    private Task RevokeSessionAsync(Guid sessionId, DateTime now, CancellationToken ct) =>
        db.RefreshTokens
            .Where(t => t.SessionId == sessionId && t.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, (DateTime?)now), ct);

    /// <summary>При входе чистим просроченные и давно закрытые токены этого пользователя, чтобы таблица не росла.</summary>
    private Task DeleteOldTokensAsync(string userId, CancellationToken ct)
    {
        var expiredBefore = Now.AddDays(-1);
        var revokedBefore = Now.AddDays(-7);
        return db.RefreshTokens
            .Where(t => t.UserId == userId && (t.ExpiresAt < expiredBefore || (t.RevokedAt != null && t.RevokedAt < revokedBefore)))
            .ExecuteDeleteAsync(ct);
    }

    private static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private static DateTime Min(DateTime a, DateTime b) => a < b ? a : b;

    private static LoginResult Fail(LoginFailure failure) => new(null, failure);
}
