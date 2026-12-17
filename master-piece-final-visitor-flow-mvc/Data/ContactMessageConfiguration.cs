using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SkillsSwap.Models;

namespace SkillsSwap.Data;

internal sealed class ContactMessageConfiguration : IEntityTypeConfiguration<ContactMessage>
{
    public void Configure(EntityTypeBuilder<ContactMessage> message)
    {
        message.ToTable("ContactMessages", table =>
        {
            table.HasCheckConstraint("CK_ContactMessages_Category", "[Category] BETWEEN 1 AND 7");
            table.HasCheckConstraint("CK_ContactMessages_Status", "[Status] BETWEEN 0 AND 4");
            table.HasCheckConstraint("CK_ContactMessages_Resolution",
                "([Status] = 2 AND [ResolvedAtUtc] IS NOT NULL) OR [Status] = 4 OR ([Status] IN (0, 1, 3) AND [ResolvedAtUtc] IS NULL)");
            table.HasCheckConstraint("CK_ContactMessages_Read",
                "([Status] = 0 AND [ReadAtUtc] IS NULL) OR ([Status] <> 0 AND [ReadAtUtc] IS NOT NULL)");
            table.HasCheckConstraint("CK_ContactMessages_RequiredText",
                "LEN(LTRIM(RTRIM([FullName]))) > 0 AND LEN(LTRIM(RTRIM([Email]))) > 0 AND " +
                "LEN(LTRIM(RTRIM([Subject]))) > 0 AND LEN(LTRIM(RTRIM([Message]))) > 0");
            table.HasCheckConstraint("CK_ContactMessages_Member", "[UserId] IS NULL OR [IsMemberSubmission] = 1");
        });
        message.Property(x => x.Id).ValueGeneratedNever();
        message.Property(x => x.FullName).HasMaxLength(100).IsRequired();
        message.Property(x => x.Email).HasMaxLength(254).IsRequired();
        message.Property(x => x.Subject).HasMaxLength(150).IsRequired();
        message.Property(x => x.Message).HasMaxLength(3000).IsRequired();
        message.Property(x => x.InternalAdminNotes).HasMaxLength(2000);
        message.Property(x => x.Version).IsRowVersion();
        message.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
        message.HasIndex(x => x.Status);
        message.HasIndex(x => new { x.CreatedAtUtc, x.Id }).IsDescending(true, true);
    }
}
