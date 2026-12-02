using Microsoft.Extensions.DependencyInjection;
using MyApp.Application.News;
using MyApp.Application.Notes;
using MyApp.Application.Search;
using MyApp.Application.Todos;

namespace MyApp.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        services.AddSingleton(TimeProvider.System);
        return services;
    }

    /// <summary>Прикладной слой сервиса задач (MyApp.Tasks.Api): задачи, проекты, заметки, поиск.</summary>
    public static IServiceCollection AddTasksApplication(this IServiceCollection services)
    {
        services.AddSingleton(TimeProvider.System);
        services.AddScoped<TodoService>();
        services.AddScoped<ProjectService>();
        services.AddScoped<NoteService>();
        services.AddScoped<SearchService>();
        return services;
    }

    /// <summary>Прикладной слой сервиса новостей (MyApp.News.Api): только то, что нужно новостям.</summary>
    public static IServiceCollection AddNewsApplication(this IServiceCollection services)
    {
        services.AddSingleton(TimeProvider.System);
        services.AddScoped<NewsService>();
        return services;
    }
}
