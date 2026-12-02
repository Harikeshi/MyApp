using MyApp.AiChatApi.Entities;
using Microsoft.EntityFrameworkCore;

namespace MyApp.AiChatApi.Data;
public class AiChatDbContext(DbContextOptions<AiChatDbContext> options) : DbContext(options)
{
    public DbSet<Provider> Providers => Set<Provider>();
    public DbSet<Model> Models => Set<Model>();
    public DbSet<Chat> Chats => Set<Chat>();
    public DbSet<Message> Messages => Set<Message>();
    public DbSet<MessageAttachment> MessageAttachments =>
        Set<MessageAttachment>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        builder.Entity<Model>()
            .HasOne(x => x.Provider)
            .WithMany(x => x.Models)
            .HasForeignKey(x => x.ProviderId);

        builder.Entity<Chat>()
            .HasOne(x => x.Model)
            .WithMany(x => x.Chats)
            .HasForeignKey(x => x.ModelId);

        // чаты всегда выбираются по пользователю
        builder.Entity<Chat>()
            .HasIndex(x => new { x.UserId, x.ModelId });

        builder.Entity<Message>()
            .HasOne(x => x.Chat)
            .WithMany(x => x.Messages)
            .HasForeignKey(x => x.ChatId);

        builder.Entity<MessageAttachment>()
            .HasOne(x => x.Message)
            .WithMany(x => x.Attachments)
            .HasForeignKey(x => x.MessageId);
    }
}