using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using MyApp.Application.Abstractions;
using MyApp.Infrastructure.Persistence;

namespace MyApp.Infrastructure.Tasks;

public static class TasksModuleExtensions
{
    /// <summary>Всё, что нужно модулю «Задачи» (задачи, проекты, заметки, поиск), для сервиса задач (MyApp.Tasks.Api).</summary>
    /// <param name="migrationsAssembly">Сборка, где лежат миграции базы задач (сборка сервиса задач).</param>
    public static IServiceCollection AddTasksModule(
        this IServiceCollection services, IConfiguration cfg, IHostEnvironment env, string migrationsAssembly)
    {
        // В тестах (среда Testing) базу подставляют сами тесты.
        if (!env.IsEnvironment("Testing"))
        {
            var connection = cfg.GetConnectionString("Tasks")
                ?? throw new InvalidOperationException(
                    "Не задано ConnectionStrings:Tasks (отдельная база сервиса задач, см. docs/UPGRADE.md).");

            services.AddDbContext<TasksDbContext>(o => o.UseNpgsql(connection, n =>
            {
                n.MigrationsAssembly(migrationsAssembly);
                n.MigrationsHistoryTable("__EFMigrationsHistory", ModuleSchemas.Tasks);   // вся база сервиса в схеме tasks
            }));
        }

        services.AddScoped<ITasksUnitOfWork>(sp => sp.GetRequiredService<TasksDbContext>());
        services.AddScoped<ITodoRepository, TodoRepository>();
        services.AddScoped<IProjectRepository, ProjectRepository>();
        services.AddScoped<INoteRepository, NoteRepository>();
        services.AddScoped<INoteImageRepository, NoteImageRepository>();
        services.AddScoped<ISearchRepository, SearchRepository>();
        services.AddScoped<TasksDataPurger>();        // вызывается служебным адресом при удалении аккаунта
        return services;
    }
}
