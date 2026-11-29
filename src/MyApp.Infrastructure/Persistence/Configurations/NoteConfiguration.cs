using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using MyApp.Domain.Notes;
using MyApp.Infrastructure.Identity;

namespace MyApp.Infrastructure.Persistence.Configurations;

[Module(ModuleSchemas.Tasks)]
public class NoteConfiguration : IEntityTypeConfiguration<Note>
{
    public void Configure(EntityTypeBuilder<Note> b)
    {
        b.ToTable("Notes", ModuleSchemas.Tasks);
        b.Property(n => n.Title).HasMaxLength(Note.MaxTitleLength);
        b.Property(n => n.Tag).HasConversion<string>().HasMaxLength(10);   // "Task" / "Faq"

        b.Property(n => n.IsMarkdown).HasDefaultValue(false);       // старые записи (HTML) получают false

        b.HasIndex(n => new { n.UserId, n.UpdatedAt });
    }
}
