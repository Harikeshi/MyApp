using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using MyApp.Domain.Notes;
using MyApp.Infrastructure.Identity;

namespace MyApp.Infrastructure.Persistence.Configurations;

[Module(ModuleSchemas.Tasks)]
public class NoteImageConfiguration : IEntityTypeConfiguration<NoteImage>
{
    public void Configure(EntityTypeBuilder<NoteImage> b)
    {
        b.ToTable("NoteImages", ModuleSchemas.Tasks);
        b.Property(i => i.ContentType).HasMaxLength(30);

        // удалили запись: её картинки удаляются вместе с ней
        b.HasOne<Note>().WithMany()
            .HasForeignKey(i => i.NoteId)
            .OnDelete(DeleteBehavior.Cascade);

        b.HasIndex(i => i.UserId);
        b.HasIndex(i => i.NoteId);
    }
}
