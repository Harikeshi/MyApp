using MyApp.Application;
using MyApp.Infrastructure;
using MyApp.Web.Endpoints;
using MyApp.Web.Extensions;
using MyApp.Web.Internal;

var builder = WebApplication.CreateBuilder(args);

// Вложения в чатах идут через этот сервис (YARP) в AiChat.Api. Лимит Kestrel по умолчанию около 30 МБ:
// держим его не меньше лимита AiChat (Storage:MaxRequestBytes). Значение можно задать: Upload__MaxRequestBytes.
builder.WebHost.ConfigureKestrel(o =>
    o.Limits.MaxRequestBodySize = builder.Configuration.GetValue("Upload:MaxRequestBytes", 45L * 1024 * 1024));

builder.AddAppLogging();

// AllowedHosts=sshch.online отсекает всё, что пришло с другим заголовком Host. Но сервисы задач, новостей и чатов
// обращаются к MyApp напрямую по http://127.0.0.1:<порт> (ключи /.well-known/jwks.json и /internal/**), и без
// исключения получали 400: ключи не загружались, каждый токен пользователя отвергался (401), а клиент выбрасывал
// человека на страницу входа с «Сессия истекла». Адреса самого сервера разрешены всегда.
builder.Services.AllowLoopbackHosts();

builder.Services
    .AddApplication()
    .AddInfrastructure(builder.Configuration, builder.Environment)
    .AddWebDefaults(builder.Configuration);

var app = builder.Build();

app.UseAppPipeline();    // порядок middleware (в том числе статические файлы) описан там
app.WarnAboutInsecureSettings();

app.MapHealth();
app.MapAccounts();
app.MapAuth();
app.MapInternal();
app.MapAiChatProxy();

app.Run();

// нужен интеграционным тестам (WebApplicationFactory<Program>)
public partial class Program { }
