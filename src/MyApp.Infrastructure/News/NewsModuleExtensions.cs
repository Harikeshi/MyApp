using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using MyApp.Application.Abstractions;
using MyApp.Infrastructure.Persistence;

namespace MyApp.Infrastructure.News;

public static class NewsModuleExtensions
{
    /// <summary>
    /// Всё, что нужно модулю «Новости», для сервиса новостей (MyApp.News.Api): своя база, репозиторий, опрос лент, переводы.
    /// </summary>
    /// <param name="migrationsAssembly">Сборка, где лежат миграции новостной базы (сборка сервиса новостей).</param>
    public static IServiceCollection AddNewsModule(
        this IServiceCollection services, IConfiguration cfg, IHostEnvironment env, string migrationsAssembly)
    {
        // В тестах (среда Testing) базу подставляют сами тесты.
        if (!env.IsEnvironment("Testing"))
        {
            var connection = cfg.GetConnectionString("News")
                ?? throw new InvalidOperationException(
                    "Не задано ConnectionStrings:News (отдельная база сервиса новостей, см. docs/NEWS_SERVICE.md).");

            services.AddDbContext<NewsDbContext>(o => o.UseNpgsql(connection, n =>
            {
                n.MigrationsAssembly(migrationsAssembly);
                // у сервиса своя база: вся она в схеме news, история миграций тоже
                n.MigrationsHistoryTable("__EFMigrationsHistory", ModuleSchemas.News);
            }));
        }

        services.AddScoped<INewsUnitOfWork>(sp => sp.GetRequiredService<NewsDbContext>());
        services.AddScoped<INewsRepository, NewsRepository>();
        services.AddScoped<NewsDataPurger>();     // вызывается служебным эндпоинтом при удалении аккаунта

        services.AddNewsFeed(env);                // опрос лент, очистка, переводы, проверка /health/news
        return services;
    }
}
