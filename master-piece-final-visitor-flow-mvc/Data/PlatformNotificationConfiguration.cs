using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SkillsSwap.Models;

namespace SkillsSwap.Data;

internal sealed class PlatformNotificationConfiguration : IEntityTypeConfiguration<PlatformNotification>
{
    public void Configure(EntityTypeBuilder<PlatformNotification> builder)
    {
        builder.ToTable("PlatformNotifications", table =>
        {
            table.HasCheckConstraint("CK_PlatformNotifications_Audience", "[Audience] IN (1, 2)");
            table.HasCheckConstraint("CK_PlatformNotifications_ReadAt", "[ReadAtUtc] IS NULL OR [ReadAtUtc] >= [CreatedAtUtc]");
        });
        builder.Property(item => item.EventKey).IsRequired().HasMaxLength(100).IsUnicode(false);
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(item => item.RecipientId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(item => new { item.RecipientId, item.Audience, item.Kind, item.EventKey }).IsUnique();
        builder.HasIndex(item => new { item.RecipientId, item.Audience, item.CreatedAtUtc, item.Id })
            .IsDescending(false, false, true, true);
        builder.HasIndex(item => new { item.RecipientId, item.Audience, item.Id }).HasFilter("[ReadAtUtc] IS NULL");
    }
}
