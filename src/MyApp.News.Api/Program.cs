using MyApp.NewsApi.Extensions;

var builder = WebApplication.CreateBuilder(args);

// Комментарии короткие (до 2000 символов), больших тел здесь не бывает.
builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = 64 * 1024);

builder.Services.AddNewsApi(builder.Configuration, builder.Environment);

var app = builder.Build();

app.UseNewsApi();
app.MapNewsApi();

app.Run();

// нужен интеграционным тестам (WebApplicationFactory<Program>)
public partial class Program { }
