using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using MyApp.Domain.Todos;
using MyApp.Infrastructure.Identity;

namespace MyApp.Infrastructure.Persistence.Configurations;

[Module(ModuleSchemas.Tasks)]
public class TodoConfiguration : IEntityTypeConfiguration<TodoItem>
{
    public void Configure(EntityTypeBuilder<TodoItem> b)
    {
        b.ToTable("Todos", ModuleSchemas.Tasks);

        // UserId (автор) и AssigneeId (исполнитель) это id из модуля аккаунтов. Внешних ключей на таблицу пользователей нет:
        // граница модулей. При удалении аккаунта задачи чистит TasksDataPurger.

        // удалили проект: его задачи удаляются вместе с ним
        b.HasOne<Project>().WithMany()
            .HasForeignKey(t => t.ProjectId)
            .OnDelete(DeleteBehavior.Cascade);

        // удалили раздел: задачи остаются в проекте, без раздела
        b.HasOne<Branch>().WithMany()
            .HasForeignKey(t => t.BranchId)
            .OnDelete(DeleteBehavior.SetNull);

        b.HasIndex(t => t.UserId);
        b.HasIndex(t => t.AssigneeId);
        b.HasIndex(t => t.ProjectId);
        b.HasIndex(t => t.BranchId);
        b.HasIndex(t => t.DueAt);                // календарь выбирает задачи по диапазону срока
    }
}
