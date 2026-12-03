using MyApp.AiChatApi.Entities;

namespace MyApp.AiChatApi.Data;

public static class DatabaseSeeder
{
    public static async Task SeedAsync(AiChatDbContext db)
    {
        if (db.Providers.Any())
            return;

        var claude = new Provider
        {
            Id = 1,
            Code = "claude",
            Name = "Anthropic Claude"
        };

        db.Providers.Add(claude);

        db.Models.AddRange(
            new Model
            { 
                Id = Guid.NewGuid(),
                ProviderId = 1,
                Code = "claude-sonnet-5-5",
                DisplayName = "Claude Sonnet 5.5",
                SupportsVision = true,
                SupportsFiles = true,
                IsActive = true
            },
            new Model
            {
                Id = Guid.NewGuid(),
                ProviderId = 1,
                Code = "claude-opus-5-5",
                DisplayName = "Claude Opus 5.5",
                SupportsVision = true,
                SupportsFiles = true,
                IsActive = true
            });

        await db.SaveChangesAsync();
    }
}