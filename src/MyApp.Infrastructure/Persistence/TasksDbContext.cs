using Microsoft.EntityFrameworkCore;
using MyApp.Application.Abstractions;
using MyApp.Domain.Notes;
using MyApp.Domain.Todos;

namespace MyApp.Infrastructure.Persistence;

/// <summary>
/// Модуль «Задачи»: задачи, проекты, заметки, картинки заметок, схема tasks.
/// Таблицы пользователей здесь нет: автор, исполнитель и владелец проекта хранятся как id-строки без внешнего ключа.
/// </summary>
public class TasksDbContext(DbContextOptions<TasksDbContext> options) : DbContext(options), ITasksUnitOfWork
{
    public DbSet<TodoItem> Todos => Set<TodoItem>();
    public DbSet<Project> Projects => Set<Project>();
    public DbSet<ProjectMember> ProjectMembers => Set<ProjectMember>();
    public DbSet<Branch> Branches => Set<Branch>();
    public DbSet<Note> Notes => Set<Note>();
    public DbSet<NoteImage> NoteImages => Set<NoteImage>();

    protected override void OnModelCreating(ModelBuilder builder) =>
        builder.ApplyModuleConfigurations(ModuleSchemas.Tasks);
}
