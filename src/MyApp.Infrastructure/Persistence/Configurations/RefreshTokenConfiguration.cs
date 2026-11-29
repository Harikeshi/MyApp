using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using MyApp.Infrastructure.Identity;

namespace MyApp.Infrastructure.Persistence.Configurations;

[Module(ModuleSchemas.Accounts)]
public class RefreshTokenConfiguration : IEntityTypeConfiguration<RefreshToken>
{
    public void Configure(EntityTypeBuilder<RefreshToken> b)
    {
        b.ToTable("RefreshTokens", ModuleSchemas.Accounts);
        b.HasKey(t => t.Id);
        b.Property(t => t.TokenHash).HasMaxLength(64);

        // поиск токена идёт только по хэшу
        b.HasIndex(t => t.TokenHash).IsUnique();
        b.HasIndex(t => t.SessionId);
        b.HasIndex(t => t.UserId);

        // удалили аккаунт: его токены удаляются вместе с ним
        b.HasOne<ApplicationUser>().WithMany()
            .HasForeignKey(t => t.UserId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
