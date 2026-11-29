using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using MyApp.Application.Abstractions;
using MyApp.Domain.Notes;
using MyApp.Domain.Todos;
using MyApp.Infrastructure.Identity;
using MyApp.Domain.News;

namespace MyApp.Infrastructure.Persistence;

public class AppDbContext(DbContextOptions<AppDbContext> options)
    : IdentityDbContext<ApplicationUser>(options), IUnitOfWork
{
    public DbSet<TodoItem> Todos => Set<TodoItem>();
    public DbSet<Project> Projects => Set<Project>();
    public DbSet<ProjectMember> ProjectMembers => Set<ProjectMember>();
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
        builder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);
    }
}
