using MyApp.AiChatApi.Data;
using MyApp.AiChatApi.Extensions;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddAiChatApi(builder.Configuration, builder.Environment, builder.WebHost);

var app = builder.Build();

app.UseAiChatApi();
app.MapAiChatApi();

// Справочник моделей: заполняется один раз, в пустой базе. В тестах базу готовит фабрика.
if (!app.Environment.IsEnvironment("Testing"))
{
    using var scope = app.Services.CreateScope();
    await DatabaseSeeder.SeedAsync(scope.ServiceProvider.GetRequiredService<AiChatDbContext>());
}

app.Run();

// нужен интеграционным тестам (WebApplicationFactory<Program>)
public partial class Program { }
