using Microsoft.EntityFrameworkCore;
using MyApp.Application.Abstractions;
using MyApp.Domain.News;

namespace MyApp.Infrastructure.Persistence;

/// <summary>
/// Модуль «Новости»: источники, новости, переводы, комментарии, жалобы, схема news.
/// Автор комментария хранится как id-строка без внешнего ключа; имя берётся из IUserDirectory.
/// </summary>
public class NewsDbContext(DbContextOptions<NewsDbContext> options) : DbContext(options), INewsUnitOfWork
{
    public DbSet<NewsSource> NewsSources => Set<NewsSource>();
    public DbSet<NewsItem> News => Set<NewsItem>();
    public DbSet<NewsComment> NewsComments => Set<NewsComment>();
    public DbSet<NewsCommentReport> NewsCommentReports => Set<NewsCommentReport>();
    public DbSet<NewsTranslation> NewsTranslations => Set<NewsTranslation>();

    protected override void OnModelCreating(ModelBuilder builder) =>
        builder.ApplyModuleConfigurations(ModuleSchemas.News);
}
