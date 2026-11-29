using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using MyApp.Infrastructure.Persistence;

namespace MyApp.NewsApi;

/// <summary>
/// Нужна только команде dotnet ef (создание миграций и скриптов для базы сервиса новостей), чтобы она не поднимала
/// весь сервис. Строка подключения: переменная ConnectionStrings__News, иначе локальная база для разработки.
/// </summary>
public sealed class NewsDbContextFactory : IDesignTimeDbContextFactory<NewsDbContext>
{
    public NewsDbContext CreateDbContext(string[] args)
    {
        var connection = Environment.GetEnvironmentVariable("ConnectionStrings__News")
            ?? "Host=localhost;Database=cupboard_news_dev;Username=postgres;Password=postgres";

        var options = new DbContextOptionsBuilder<NewsDbContext>()
            .UseNpgsql(connection, n =>
            {
                n.MigrationsAssembly(typeof(NewsDbContextFactory).Assembly.GetName().Name);
                n.MigrationsHistoryTable("__EFMigrationsHistory", ModuleSchemas.News);
            })
            .Options;

        return new NewsDbContext(options);
    }
}
