using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using MyApp.Application.Abstractions;
using MyApp.Application.Accounts;
using MyApp.Infrastructure.Auth;
using MyApp.Infrastructure.Captcha;
using MyApp.Infrastructure.Email;
using MyApp.Infrastructure.Identity;
using MyApp.Infrastructure.Persistence;

namespace MyApp.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration cfg, IHostEnvironment env)
    {
        // ---------- база данных ----------
        // Здесь только аккаунты (Identity и сессии), схема accounts в своей базе. Задачи и новости работают отдельными
        // сервисами со своими базами (MyApp.Tasks.Api, MyApp.News.Api): в этом процессе их таблиц нет вообще.
        // Подключение: ConnectionStrings:Accounts, иначе DefaultConnection. В тестах (среда Testing) базу подставляет ApiFactory.
        if (!env.IsEnvironment("Testing"))
        {
            var accountsConnection = cfg.GetConnectionString("Accounts") ?? cfg.GetConnectionString("DefaultConnection");
            services.AddDbContext<AccountsDbContext>(o => o.UseNpgsql(accountsConnection,
                n => n.MigrationsHistoryTable("__EFMigrationsHistory", ModuleSchemas.Accounts)));
        }

        // Справочник пользователей: на него опираются другие сервисы (имена, существование, поиск) через служебные адреса.
        services.AddScoped<IUserDirectory, UserDirectory>();
        services.AddScoped<IUserNames>(sp => sp.GetRequiredService<IUserDirectory>());

        // ---------- captcha ----------
        services.AddOptions<TurnstileOptions>().BindConfiguration(TurnstileOptions.SectionName);
        services.AddSingleton<ICaptchaVerifier, TurnstileCaptchaVerifier>();

        // ---------- Identity ----------
        services.AddIdentityApiEndpoints<ApplicationUser>(o =>
        {
            o.SignIn.RequireConfirmedEmail = true;
            o.User.RequireUniqueEmail = true;

            // Перебор паролей: после N неудач вход закрывается на время (считается на аккаунт, не на IP).
            o.Lockout.AllowedForNewUsers = true;
            o.Lockout.MaxFailedAccessAttempts = cfg.GetValue("Auth:MaxFailedAttempts", 5);
            o.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(cfg.GetValue("Auth:LockoutMinutes", 15));

            // длина важнее сложности; действует для новых и сменяемых паролей, старые продолжают работать
            o.Password.RequiredLength = cfg.GetValue("Auth:PasswordMinLength", 10);
        })
        .AddEntityFrameworkStores<AccountsDbContext>();

        // ---------- токены: JWT с подписью ES256 ----------
        // Identity по-прежнему хранит пользователей и пароли и шлёт письма (подтверждение почты, сброс пароля),
        // но токены теперь выдаёт AuthService, а не встроенный /login. Подробности: docs/AUTH.md.
        services.AddOptions<AuthOptions>().BindConfiguration(AuthOptions.SectionName);
        services.AddSingleton<SigningKeyStore>();
        services.AddSingleton<ServiceTokenFactory>();   // токены для вызовов между сервисами (удаление данных пользователя в новостях)      // ключи читаются при старте; нет ключа в Production = приложение не запустится
        services.AddScoped<IAuthService, AuthService>();

        // AddIdentityApiEndpoints выбрал своей схемой по умолчанию «Identity.Bearer» (зашифрованные билеты).
        // Здесь схема по умолчанию меняется на JWT: все .RequireAuthorization() проверяют именно его.
        services.AddAuthentication(o =>
        {
            o.DefaultScheme = JwtBearerDefaults.AuthenticationScheme;
            o.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
            o.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
        })
        .AddJwtBearer();

        services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
            .Configure<SigningKeyStore, IOptions<AuthOptions>>((o, store, auth) =>
            {
                // sub из токена превращается в ClaimTypes.NameIdentifier: так id пользователя читают
                // и Identity, и CurrentUser, и ограничитель запросов.
                o.MapInboundClaims = true;

                o.TokenValidationParameters = new TokenValidationParameters
                {
                    // кем выдан: чужие токены, даже с верной подписью, не принимаются
                    ValidateIssuer = true,
                    ValidIssuer = auth.Value.Issuer,

                    // для кого выдан: MyApp принимает только токены с aud = cupboard-main
                    ValidateAudience = true,
                    ValidAudience = AuthOptions.MainAudience,

                    // срок: запас 30 секунд на расхождение часов
                    ValidateLifetime = true,
                    RequireExpirationTime = true,
                    ClockSkew = TimeSpan.FromSeconds(30),

                    // подпись: только наши ключи и только ES256 (защита от подмены алгоритма, например alg=none или HS256)
                    RequireSignedTokens = true,
                    ValidateIssuerSigningKey = true,
                    IssuerSigningKeys = store.ValidationKeys,
                    ValidAlgorithms = [SecurityAlgorithms.EcdsaSha256]
                };
            });

        services.AddScoped<IAccountService, IdentityAccountService>();

        // ---------- почта ----------
        // Production по умолчанию Resend, остальные среды (Development, Testing) пишут письма в журнал.
        // Переключатель: Email__Provider = Resend | Logging
        services.AddHttpClient();

        var provider = cfg["Email:Provider"] ?? (env.IsProduction() ? "Resend" : "Logging");
        if (provider.Equals("Resend", StringComparison.OrdinalIgnoreCase))
        {
            // Без ключей приложение не запустится (и выкладка откатится), а не упадёт при первой регистрации.
            services.AddOptions<ResendOptions>()
                .BindConfiguration("Resend")
                .ValidateDataAnnotations()
                .ValidateOnStart();
            services.AddSingleton<IEmailGateway, ResendEmailGateway>();
        }
        else
        {
            services.AddSingleton<IEmailGateway, LoggingEmailGateway>();
        }

        // Регистрируется ПОСЛЕ AddIdentityApiEndpoints, чтобы заменить стандартный отправитель.
        services.AddSingleton<IEmailSender<ApplicationUser>, IdentityEmailSender>();

        // ---------- проверки состояния ----------
        var health = services.AddHealthChecks()
            .AddDbContextCheck<AccountsDbContext>("database", tags: ["ready"]);

        if (!env.IsEnvironment("Testing"))
            health.AddCheck<MigrationsHealthCheck<AccountsDbContext>>("migrations", tags: ["ready"]);

        return services;
    }
}