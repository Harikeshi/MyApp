using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using MyApp.AiChatApi.Data;

namespace MyApp.AiChatApi;

/// <summary>
/// Нужна только команде dotnet ef (миграции и скрипты базы чатов), чтобы она не поднимала весь сервис.
/// Строка подключения: переменная ConnectionStrings__Default, иначе локальная база для разработки.
/// </summary>
public sealed class AiChatDbContextFactory : IDesignTimeDbContextFactory<AiChatDbContext>
{
    public AiChatDbContext CreateDbContext(string[] args)
    {
        var connection = Environment.GetEnvironmentVariable("ConnectionStrings__Default")
            ?? "Host=localhost;Database=aichatdb_dev;Username=postgres;Password=postgres";

        var options = new DbContextOptionsBuilder<AiChatDbContext>()
            .UseNpgsql(connection)
            .Options;

        return new AiChatDbContext(options);
    }
}
