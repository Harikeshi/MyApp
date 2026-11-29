using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using MyApp.Domain.Todos;
using MyApp.Infrastructure.Identity;

namespace MyApp.Infrastructure.Persistence.Configurations;

[Module(ModuleSchemas.Tasks)]
public class ProjectConfiguration : IEntityTypeConfiguration<Project>
{
    public void Configure(EntityTypeBuilder<Project> b)
    {
        b.ToTable("Projects", ModuleSchemas.Tasks);
        b.Property(p => p.Name).HasMaxLength(Project.MaxNameLength);

        // OwnerId это id из модуля аккаунтов, без внешнего ключа (см. TodoConfiguration)

        b.HasMany(p => p.Members).WithOne()
            .HasForeignKey(m => m.ProjectId)
            .OnDelete(DeleteBehavior.Cascade);
        b.Navigation(p => p.Members).UsePropertyAccessMode(PropertyAccessMode.Field);

        b.HasMany(p => p.Branches).WithOne()
            .HasForeignKey(x => x.ProjectId)
            .OnDelete(DeleteBehavior.Cascade);
        b.Navigation(p => p.Branches).UsePropertyAccessMode(PropertyAccessMode.Field);

        b.HasIndex(p => p.OwnerId);
    }
}

[Module(ModuleSchemas.Tasks)]
public class ProjectMemberConfiguration : IEntityTypeConfiguration<ProjectMember>
{
    public void Configure(EntityTypeBuilder<ProjectMember> b)
    {
        b.ToTable("ProjectMembers", ModuleSchemas.Tasks);
        b.HasKey(m => new { m.ProjectId, m.UserId });

        b.HasIndex(m => m.UserId);              // «в каких проектах я ответственный»
    }
}

[Module(ModuleSchemas.Tasks)]
public class BranchConfiguration : IEntityTypeConfiguration<Branch>
{
    public void Configure(EntityTypeBuilder<Branch> b)
    {
        b.ToTable("Branches", ModuleSchemas.Tasks);
        b.Property(x => x.Name).HasMaxLength(Branch.MaxNameLength);
        b.HasIndex(x => x.ProjectId);
    }
}
