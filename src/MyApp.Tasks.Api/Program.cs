using MyApp.TasksApi.Extensions;

var builder = WebApplication.CreateBuilder(args);

// Самое большое тело: текст заметки (до 10 млн символов). Точнее по адресам лимиты задаёт RequestLimitsMiddleware.
builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = 12L * 1024 * 1024 + 256 * 1024);

builder.Services.AddTasksApi(builder.Configuration, builder.Environment);

var app = builder.Build();

app.UseTasksApi();
app.MapTasksApi();

app.Run();

// нужен интеграционным тестам (WebApplicationFactory<Program>)
public partial class Program { }
