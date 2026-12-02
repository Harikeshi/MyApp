using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using MyApp.Infrastructure.Persistence;

namespace MyApp.TasksApi;

/// <summary>
/// Нужна только команде dotnet ef (создание миграций и скриптов для базы сервиса задач), чтобы она не поднимала весь сервис.
/// Строка подключения: переменная ConnectionStrings__Tasks, иначе локальная база для разработки.
/// </summary>
public sealed class TasksDbContextFactory : IDesignTimeDbContextFactory<TasksDbContext>
{
    public TasksDbContext CreateDbContext(string[] args)
    {
        var connection = Environment.GetEnvironmentVariable("ConnectionStrings__Tasks")
            ?? "Host=localhost;Database=cupboard_tasks_dev;Username=postgres;Password=postgres";

        var options = new DbContextOptionsBuilder<TasksDbContext>()
            .UseNpgsql(connection, n =>
            {
                n.MigrationsAssembly(typeof(TasksDbContextFactory).Assembly.GetName().Name);
                n.MigrationsHistoryTable("__EFMigrationsHistory", ModuleSchemas.Tasks);
            })
            .Options;

        return new TasksDbContext(options);
    }
}
