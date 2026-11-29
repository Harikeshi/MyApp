using System.Reflection;
using Microsoft.EntityFrameworkCore;

namespace MyApp.Infrastructure.Persistence;

/// <summary>
/// Модули приложения и их схемы в PostgreSQL. Одно имя означает три вещи: модуль, схему в базе и (позже) отдельную базу
/// отдельного сервиса. Таблицы модуля лежат только в его схеме, таблиц других модулей он не видит.
/// </summary>
public static class ModuleSchemas
{
    /// <summary>Пользователи, пароли, сессии (Identity, RefreshTokens).</summary>
    public const string Accounts = "accounts";

    /// <summary>Задачи, проекты, заметки и их картинки.</summary>
    public const string Tasks = "tasks";

    /// <summary>Новости, переводы, комментарии, жалобы.</summary>
    public const string News = "news";
}

/// <summary>Помечает класс настроек таблицы (IEntityTypeConfiguration) модулем, которому принадлежит таблица.</summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
public sealed class ModuleAttribute(string schema) : Attribute
{
    public string Schema { get; } = schema;
}

public static class ModuleModelExtensions
{
    /// <summary>Подключает настройки таблиц только указанных модулей. Так каждый контекст видит лишь свои таблицы.</summary>
    public static ModelBuilder ApplyModuleConfigurations(this ModelBuilder builder, params string[] modules) =>
        builder.ApplyConfigurationsFromAssembly(
            typeof(ModuleAttribute).Assembly,
            type => type.GetCustomAttribute<ModuleAttribute>() is { } module && modules.Contains(module.Schema));
}
