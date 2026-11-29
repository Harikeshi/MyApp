using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using MyApp.Application.Abstractions;
using MyApp.Infrastructure.Persistence;

namespace MyApp.Tests;

/// <summary>
/// «Архитектурные» тесты: границы модулей не должны размываться незаметно. Базы они не касаются: модель EF строится
/// без подключения (строка подключения ненастоящая).
/// </summary>
public class ModuleBoundaryTests
{
    private const string FakeConnection = "Host=localhost;Database=none;Username=none;Password=none";

    private static IModel Model<TContext>(Func<DbContextOptions<TContext>, TContext> create) where TContext : DbContext
    {
        var options = new DbContextOptionsBuilder<TContext>().UseNpgsql(FakeConnection).Options;
        // DesignTimeModel хранит настройки таблиц (схемы, имена, колонки), которых нет в обычной модели времени выполнения
        return create(options).GetService<IDesignTimeModel>().Model;
    }

    private static IModel Accounts() => Model<AccountsDbContext>(o => new AccountsDbContext(o));
    private static IModel Tasks() => Model<TasksDbContext>(o => new TasksDbContext(o));
    private static IModel News() => Model<NewsDbContext>(o => new NewsDbContext(o));
    private static IModel All() => Model<AppDbContext>(o => new AppDbContext(o));

    private static IEnumerable<string> Tables(IModel model) =>
        model.GetEntityTypes().Select(e => $"{e.GetSchema()}.{e.GetTableName()}").Order(StringComparer.Ordinal);

    private static IEnumerable<string> Columns(IModel model) =>
        model.GetEntityTypes()
            .SelectMany(e => e.GetProperties().Select(p => $"{e.GetSchema()}.{e.GetTableName()}.{p.GetColumnName()}"))
            .Order(StringComparer.Ordinal);

    [Fact]
    public void Each_module_has_only_its_own_tables_in_its_own_schema()
    {
        Assert.All(Tables(Tasks()), t => Assert.StartsWith("tasks.", t));
        Assert.Equal(
            new[] { "tasks.Branches", "tasks.NoteImages", "tasks.Notes", "tasks.ProjectMembers", "tasks.Projects", "tasks.Todos" },
            Tables(Tasks()).ToArray());

        Assert.All(Tables(News()), t => Assert.StartsWith("news.", t));
        Assert.Equal(
            new[] { "news.News", "news.NewsCommentReports", "news.NewsComments", "news.NewsSources", "news.NewsTranslations" },
            Tables(News()).ToArray());

        Assert.All(Tables(Accounts()), t => Assert.StartsWith("accounts.", t));
        Assert.Contains("accounts.AspNetUsers", Tables(Accounts()));
        Assert.Contains("accounts.RefreshTokens", Tables(Accounts()));
        Assert.DoesNotContain(Tables(Accounts()), t => t.Contains("Todos") || t.Contains("News") || t.Contains("Notes"));
    }

    [Fact]
    public void No_foreign_key_crosses_a_schema()
    {
        // Модель AppDbContext описывает всю базу. Если здесь есть ключ из одной схемы в другую, граница модулей нарушена
        // (при переносе модуля в отдельную базу такой ключ нельзя сохранить).
        var crossing = All().GetEntityTypes()
            .SelectMany(e => e.GetForeignKeys())
            .Where(fk => fk.DeclaringEntityType.GetSchema() != fk.PrincipalEntityType.GetSchema())
            .Select(fk => $"{fk.DeclaringEntityType.GetSchema()}.{fk.DeclaringEntityType.GetTableName()} -> " +
                          $"{fk.PrincipalEntityType.GetSchema()}.{fk.PrincipalEntityType.GetTableName()}")
            .ToList();

        Assert.Empty(crossing);
    }

    [Fact]
    public void Migration_model_is_exactly_the_union_of_the_module_models()
    {
        // AppDbContext (миграции) и контексты модулей собираются из одних и тех же настроек. Если кто-то добавил таблицу
        // или колонку в одном месте и забыл в другом, этот тест покажет расхождение.
        var union = Tables(Accounts()).Concat(Tables(Tasks())).Concat(Tables(News())).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(union, Tables(All()).ToList());

        var unionColumns = Columns(Accounts()).Concat(Columns(Tasks())).Concat(Columns(News())).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(unionColumns, Columns(All()).ToList());
    }

    [Fact]
    public void A_class_never_uses_the_contexts_of_two_modules()
    {
        // Код модуля получает только контекст своего модуля. Класс с двумя контекстами сразу «сшивает» модули.
        var offenders = typeof(AccountsDbContext).Assembly.GetTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false })
            .Select(t => new
            {
                Type = t,
                Contexts = t.GetConstructors()
                    .SelectMany(c => c.GetParameters())
                    .Select(p => p.ParameterType)
                    .Where(p => typeof(DbContext).IsAssignableFrom(p))
                    .Distinct()
                    .ToList()
            })
            .Where(x => x.Contexts.Count > 1)
            .Select(x => x.Type.Name)
            .ToList();

        Assert.Empty(offenders);
    }

    [Fact]
    public void Repositories_use_the_context_of_their_own_module()
    {
        static Type ContextOf(Type implementation) => implementation.GetConstructors().Single()
            .GetParameters().Single(p => typeof(DbContext).IsAssignableFrom(p.ParameterType)).ParameterType;

        var assembly = typeof(AccountsDbContext).Assembly;
        (Type Port, Type Context)[] expected =
        [
            (typeof(ITodoRepository), typeof(TasksDbContext)),
            (typeof(IProjectRepository), typeof(TasksDbContext)),
            (typeof(INoteRepository), typeof(TasksDbContext)),
            (typeof(INoteImageRepository), typeof(TasksDbContext)),
            (typeof(ISearchRepository), typeof(TasksDbContext)),
            (typeof(INewsRepository), typeof(NewsDbContext)),
            (typeof(IUserDirectory), typeof(AccountsDbContext)),
            (typeof(IAuthService), typeof(AccountsDbContext)),
        ];

        foreach (var (port, context) in expected)
        {
            var implementation = assembly.GetTypes().Single(t => t is { IsClass: true, IsAbstract: false } && port.IsAssignableFrom(t));
            Assert.Equal(context, ContextOf(implementation));
        }
    }
}
