using Microsoft.EntityFrameworkCore;
using SkillsSwap.Models;

namespace SkillsSwap.Data;

internal static class ExpertVerificationConfiguration
{
    public static void ConfigureExpertVerification(this ModelBuilder builder)
    {
        var application = builder.Entity<ExpertApplication>();
        application.Property(x => x.Id).UseIdentityColumn();
        application.Property(x => x.RowVersion).IsRowVersion();
        application.HasOne(x => x.Skill).WithMany().HasForeignKey(x => x.SkillId).OnDelete(DeleteBehavior.Restrict);
        application.HasOne(x => x.CurrentRevision).WithMany()
            .HasForeignKey(x => new { x.Id, x.CurrentRevisionNumber })
            .HasPrincipalKey(x => new { x.ExpertApplicationId, x.RevisionNumber }).OnDelete(DeleteBehavior.Restrict);

        var revision = builder.Entity<ExpertApplicationRevision>();
        revision.HasAlternateKey(x => new { x.ExpertApplicationId, x.RevisionNumber });
        revision.HasAlternateKey(x => new { x.ExpertApplicationId, x.Id });
        revision.HasOne(x => x.Application).WithMany().HasForeignKey(x => x.ExpertApplicationId).OnDelete(DeleteBehavior.Restrict);
        revision.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.SubmittedByUserId).OnDelete(DeleteBehavior.Restrict);
        revision.Property(x => x.SubmittedAtUtc).HasDefaultValueSql("SYSUTCDATETIME()");
        revision.ToTable(table => table.HasCheckConstraint("CK_ExpertRevision_Number", "[RevisionNumber] > 0"));

        var document = builder.Entity<ExpertApplicationDocument>();
        document.Property(x => x.Id).ValueGeneratedNever();
        document.HasOne(x => x.Revision).WithMany().HasForeignKey(x => x.RevisionId).OnDelete(DeleteBehavior.Restrict);
        document.HasIndex(x => x.StorageKey).IsUnique();
        document.HasIndex(x => x.RevisionId).IsUnique().HasFilter("[Type] = 0");
        document.Property(x => x.CreatedAtUtc).HasDefaultValueSql("SYSUTCDATETIME()");
        document.ToTable(table => table.HasCheckConstraint("CK_ExpertDocument_Metadata",
            "[SizeBytes] BETWEEN 1 AND 5242880 AND [Type] IN (0, 1) AND [Status] IN (0, 1, 2, 3) AND [ContentType] = 'application/pdf'"));

        var audit = builder.Entity<ExpertApplicationEvent>();
        audit.HasOne<ExpertApplication>().WithMany().HasForeignKey(x => x.ExpertApplicationId).OnDelete(DeleteBehavior.Restrict);
        audit.HasOne<ExpertApplicationRevision>().WithMany().HasForeignKey(x => new { x.ExpertApplicationId, x.RevisionId })
            .HasPrincipalKey(x => new { x.ExpertApplicationId, x.Id }).OnDelete(DeleteBehavior.Restrict);
        audit.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.ActorUserId).OnDelete(DeleteBehavior.Restrict);
        audit.Property(x => x.CreatedAtUtc).HasDefaultValueSql("SYSUTCDATETIME()");
    }
}
