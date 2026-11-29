using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using MyApp.Domain.News;
using MyApp.Domain.Notes;
using MyApp.Domain.Todos;
using MyApp.Infrastructure.Identity;

namespace MyApp.Infrastructure.Persistence;

/// <summary>
/// Контекст ТОЛЬКО для миграций и проверки «все миграции применены». Приложение им не пользуется: в коде работают
/// AccountsDbContext, TasksDbContext и NewsDbContext, и каждый видит только свои таблицы.
///
/// Здесь собраны таблицы всех модулей, потому что база пока одна и миграции у неё общие. Настройки таблиц берутся из тех же
/// классов, что и у модулей, поэтому расхождения быть не может (это проверяет ModuleBoundaryTests).
/// Когда модуль уйдёт в отдельный сервис и свою базу, у него появятся собственные миграции, а из этого контекста он исчезнет.
///
/// Команды EF для этого контекста всегда с ключом --context AppDbContext.
/// </summary>
public class AppDbContext(DbContextOptions<AppDbContext> options) : IdentityDbContext<ApplicationUser>(options)
{
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<TodoItem> Todos => Set<TodoItem>();
    public DbSet<Project> Projects => Set<Project>();
    public DbSet<ProjectMember> ProjectMembers => Set<ProjectMember>();
    public DbSet<Branch> Branches => Set<Branch>();
    public DbSet<Note> Notes => Set<Note>();
    public DbSet<NoteImage> NoteImages => Set<NoteImage>();
    public DbSet<NewsSource> NewsSources => Set<NewsSource>();
    public DbSet<NewsItem> News => Set<NewsItem>();
    public DbSet<NewsComment> NewsComments => Set<NewsComment>();
    public DbSet<NewsCommentReport> NewsCommentReports => Set<NewsCommentReport>();
    public DbSet<NewsTranslation> NewsTranslations => Set<NewsTranslation>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.HasDefaultSchema(ModuleSchemas.Accounts);       // таблицы Identity; у остальных схема задана в их настройках
        builder.ApplyModuleConfigurations(ModuleSchemas.Accounts, ModuleSchemas.Tasks, ModuleSchemas.News);
    }
}
