using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using MyApp.Infrastructure.Identity;

namespace MyApp.Infrastructure.Persistence;

/// <summary>
/// Модуль «Аккаунты»: пользователи и пароли (Identity) и сессии (RefreshTokens), схема accounts.
/// Единственное место, где есть таблица пользователей. Остальные модули хранят id пользователя просто строкой,
/// без внешнего ключа, а имя и существование пользователя узнают через IUserDirectory.
/// </summary>
public class AccountsDbContext(DbContextOptions<AccountsDbContext> options) : IdentityDbContext<ApplicationUser>(options)
{
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.HasDefaultSchema(ModuleSchemas.Accounts);       // и таблицы AspNet*, которые описывает сам Identity
        builder.ApplyModuleConfigurations(ModuleSchemas.Accounts);
    }
}
