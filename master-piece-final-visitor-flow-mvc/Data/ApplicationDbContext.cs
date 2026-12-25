using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using SkillsSwap.Models;

namespace SkillsSwap.Data;

public sealed class ApplicationDbContext(DbContextOptions<ApplicationDbContext> options,
    NotificationSettings? notificationSettings = null, TimeProvider? notificationClock = null)
    : IdentityDbContext<ApplicationUser, IdentityRole<Guid>, Guid>(options)
{
    internal bool NotificationsEnabled => notificationSettings?.Enabled == true;
    internal TimeProvider NotificationClock => notificationClock ?? TimeProvider.System;
    public DbSet<PlatformNotification> PlatformNotifications => Set<PlatformNotification>();

    public DbSet<MemberAccountStatusHistory> MemberAccountStatusHistory => Set<MemberAccountStatusHistory>();
    public DbSet<ContactMessage> ContactMessages => Set<ContactMessage>();
    public DbSet<Category> Categories => Set<Category>();
    public DbSet<SubCategory> SubCategories => Set<SubCategory>();
    public DbSet<Skill> Skills => Set<Skill>();
    public DbSet<UserSkill> UserSkills => Set<UserSkill>();
    public DbSet<ExpertApplication> ExpertApplications => Set<ExpertApplication>();
    public DbSet<ExpertApplicationRevision> ExpertApplicationRevisions => Set<ExpertApplicationRevision>();
    public DbSet<ExpertApplicationDocument> ExpertApplicationDocuments => Set<ExpertApplicationDocument>();
    public DbSet<ExpertApplicationEvent> ExpertApplicationEvents => Set<ExpertApplicationEvent>();
    public DbSet<ExpertAvailability> ExpertAvailabilities => Set<ExpertAvailability>();
    public DbSet<Plan> Plans => Set<Plan>();
    public DbSet<Subscription> Subscriptions => Set<Subscription>();
    public DbSet<Payment> Payments => Set<Payment>();
    public DbSet<LearningRequest> LearningRequests => Set<LearningRequest>();
    public DbSet<LearningSession> LearningSessions => Set<LearningSession>();
    public DbSet<SessionScheduleProposal> SessionScheduleProposals => Set<SessionScheduleProposal>();
    public DbSet<LearningSessionRequest> LearningSessionRequests => Set<LearningSessionRequest>();
    public DbSet<SessionAbsenceRequest> SessionAbsenceRequests => Set<SessionAbsenceRequest>();
    public DbSet<SessionScheduleHistory> SessionScheduleHistory => Set<SessionScheduleHistory>();
    public DbSet<Message> Messages => Set<Message>();
    public DbSet<Review> Reviews => Set<Review>();
    public DbSet<CareerPath> CareerPaths => Set<CareerPath>();
    public DbSet<CareerPathStep> CareerPathSteps => Set<CareerPathStep>();

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        ProtectExpertHistory();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        ProtectExpertHistory();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    private void ProtectExpertHistory()
    {
        foreach (var entry in ChangeTracker.Entries())
        {
            if ((entry.Entity is ExpertApplicationRevision or ExpertApplicationEvent &&
                entry.State is EntityState.Modified or EntityState.Deleted) ||
                (entry.Entity is ExpertApplicationDocument && (entry.State == EntityState.Deleted ||
                 entry.State == EntityState.Modified && entry.Properties.Any(p => p.IsModified &&
                     p.Metadata.Name is not (nameof(ExpertApplicationDocument.RetainUntilUtc) or nameof(ExpertApplicationDocument.DeletedAtUtc))))))
                throw new InvalidOperationException("Expert verification history is immutable.");
        }
    }

    protected override void OnModelCreating(ModelBuilder b)
    {
        base.OnModelCreating(b);
        b.ApplyConfiguration(new ContactMessageConfiguration());

        // Keep the deployed Identity column definitions when enabling the v3 passkey store.
        var login = b.Entity<IdentityUserLogin<Guid>>();
        login.Property(x => x.LoginProvider).Metadata.SetMaxLength(null);
        login.Property(x => x.ProviderKey).Metadata.SetMaxLength(null);
        var token = b.Entity<IdentityUserToken<Guid>>();
        token.Property(x => x.LoginProvider).Metadata.SetMaxLength(null);
        token.Property(x => x.Name).Metadata.SetMaxLength(null);
        b.Entity<ApplicationUser>().Property(x => x.PhoneNumber).Metadata.SetMaxLength(null);

        var history = b.Entity<MemberAccountStatusHistory>();
        history.ToTable("MemberAccountStatusHistory", table =>
        {
            table.HasCheckConstraint("CK_MemberAccountStatusHistory_StatusTransition",
                "[PreviousStatus] IN (0, 1, 2) AND [NewStatus] IN (0, 1, 2) AND [PreviousStatus] <> [NewStatus]");
            table.HasCheckConstraint("CK_MemberAccountStatusHistory_Reason", "LEN(LTRIM(RTRIM([Reason]))) BETWEEN 10 AND 1000");
        });
        history.Property(entry => entry.Reason).HasMaxLength(1000).IsRequired();
        history.HasOne(entry => entry.Member).WithMany().HasForeignKey(entry => entry.MemberId).OnDelete(DeleteBehavior.Restrict);
        history.HasOne(entry => entry.Administrator).WithMany().HasForeignKey(entry => entry.AdministratorId).OnDelete(DeleteBehavior.Restrict);
        history.HasIndex(entry => new { entry.MemberId, entry.ChangedAtUtc }).IsDescending(false, true);

        b.Entity<Category>().HasIndex(x => x.Slug).IsUnique();
        b.Entity<SubCategory>().HasIndex(x => new { x.CategoryId, x.Slug }).IsUnique();
        b.Entity<Skill>().HasIndex(x => x.Slug).IsUnique();
        b.Entity<UserSkill>().HasKey(x => new { x.UserId, x.SkillId, x.Intent });
        b.Entity<ExpertApplication>().HasIndex(x => new { x.UserId, x.SkillId }).IsUnique();
        b.ConfigureExpertVerification();
        b.ConfigureExpertBooking();
        b.Entity<ExpertAvailability>().ToTable(t => t.HasCheckConstraint("CK_ExpertAvailability_Time", "[StartsAt] < [EndsAt]"));
        b.Entity<Plan>().HasIndex(x => x.Code).IsUnique();
        b.Entity<Plan>().Property(x => x.MonthlyPrice).HasPrecision(10, 2);
        b.Entity<Plan>().Property(x => x.YearlyPrice).HasPrecision(10, 2);
        b.Entity<Plan>().Property(x => x.AdditionalExpertPrice).HasPrecision(10, 2);
        b.Entity<Plan>().Property(x => x.ExpertSharePercent).HasPrecision(5, 2);
        b.Entity<Subscription>().HasIndex(x => new { x.UserId, x.Status, x.EndsAtUtc });
        b.Entity<ExpertCreditAllocation>().HasKey(x => new { x.SubscriptionId, x.StartsAtUtc });
        b.Entity<ExpertCreditAllocation>().ToTable(t => t.HasCheckConstraint("CK_ExpertCredits_PeriodBalance",
            "[StartsAtUtc] < [EndsAtUtc] AND [Allocated] >= 0 AND [Remaining] BETWEEN 0 AND [Allocated]"));
        b.Entity<Payment>().Property(x => x.Amount).HasPrecision(10, 2);
        b.Entity<Payment>().HasIndex(x => new { x.Provider, x.ProviderReference }).IsUnique();

        var paypal = b.Entity<PayPalCheckoutAttempt>();
        paypal.ToTable("PayPalCheckoutAttempts", table =>
        {
            table.HasCheckConstraint("CK_PayPalCheckoutAttempts_State",
                "[State] BETWEEN 0 AND 3 AND [Evidence] BETWEEN 0 AND 4 AND " +
                "(([State] = 3 AND [ResolvedAtUtc] IS NOT NULL) OR ([State] <> 3 AND [ResolvedAtUtc] IS NULL)) AND " +
                "([State] NOT IN (1, 2) OR ([OrderId] IS NOT NULL AND [CaptureAuthorizedAtUtc] IS NOT NULL)) AND " +
                "([CaptureId] IS NULL OR [CaptureAuthorizedAtUtc] IS NOT NULL)");
            table.HasCheckConstraint("CK_PayPalCheckoutAttempts_RequestIds", "[CreateRequestId] <> [CaptureRequestId]");
        });
        paypal.HasKey(x => x.PaymentId);
        paypal.HasOne(x => x.Payment).WithOne().HasForeignKey<PayPalCheckoutAttempt>(x => x.PaymentId);
        paypal.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UserId);
        paypal.Property(x => x.OrderId).HasMaxLength(64).IsUnicode(false).UseCollation("Latin1_General_100_BIN2");
        paypal.Property(x => x.CaptureId).HasMaxLength(64).IsUnicode(false).UseCollation("Latin1_General_100_BIN2");
        paypal.Property(x => x.ApprovalUrl).HasMaxLength(2048);
        paypal.HasIndex(x => x.OrderId).IsUnique().HasFilter("[OrderId] IS NOT NULL");
        paypal.HasIndex(x => x.CaptureId).IsUnique().HasFilter("[CaptureId] IS NOT NULL");
        paypal.HasIndex(x => x.UserId).IsUnique().HasFilter("[ResolvedAtUtc] IS NULL");
        paypal.HasIndex(x => x.CreateRequestId).IsUnique();
        paypal.HasIndex(x => x.CaptureRequestId).IsUnique();

        b.Entity<LearningRequest>().HasOne(x => x.Learner).WithMany().HasForeignKey(x => x.LearnerId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<LearningRequest>().HasOne(x => x.Teacher).WithMany().HasForeignKey(x => x.TeacherId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<LearningRequest>().ToTable(t => t.HasCheckConstraint("CK_LearningRequest_NotSelf", "[LearnerId] <> [TeacherId]"));
        ConfigureSessionFoundation(b);
        DirectSchedulingModel.Configure(b);
        b.Entity<Message>().HasOne(x => x.Sender).WithMany().HasForeignKey(x => x.SenderId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<Message>().HasIndex(x => new { x.LearningRequestId, x.SentAtUtc });
        var attachment = b.Entity<ChatAttachment>();
        attachment.HasKey(a => a.MessageId);
        attachment.HasOne(a => a.Message).WithOne().HasForeignKey<ChatAttachment>(a => a.MessageId);
        attachment.Property(a => a.FileName).HasMaxLength(180);
        attachment.Property(a => a.StorageKey).HasMaxLength(64).IsUnicode(false);
        attachment.HasIndex(a => a.StorageKey).IsUnique();
        attachment.HasIndex(a => a.UploadedAtUtc);
        attachment.ToTable("ChatAttachments", t => t.HasCheckConstraint("CK_ChatAttachment_Size", "[SizeBytes] > 0 AND [SizeBytes] <= 5242880"));
        b.Entity<Review>().HasIndex(x => x.LearningSessionId).IsUnique();
        b.Entity<Review>().ToTable(t => t.HasCheckConstraint("CK_Review_Rating", "[Rating] BETWEEN 1 AND 5"));

        b.Entity<CareerPath>().HasIndex(x => new { x.UserId, x.Status });
        b.Entity<CareerPath>().HasIndex(x => x.UserId, "IX_CareerPaths_OneActivePerUser")
            .IsUnique().HasFilter($"[Status] = {(int)CareerPathStatus.Active}");
        b.Entity<CareerPath>().HasIndex(x => x.SourcePreviewId).IsUnique().HasFilter("[SourcePreviewId] IS NOT NULL");
        b.Entity<CareerPathStep>().HasIndex(x => new { x.CareerPathId, x.Order }).IsUnique();
        b.Entity<CareerPathStep>().ToTable(t => t.HasCheckConstraint("CK_CareerPathStep_Order", "[Order] > 0"));

        var generation = b.Entity<AcademicPathGeneration>();
        generation.ToTable("AcademicPathGenerations");
        generation.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
        generation.HasIndex(x => new { x.UserId, x.GeneratedAtUtc });
        generation.HasIndex(x => x.GeneratedAtUtc);

        // Prevent cascade cycles and accidental loss of audit-worthy decisions.
        foreach (var fk in b.Model.GetEntityTypes().SelectMany(e => e.GetForeignKeys()))
            if (fk.PrincipalEntityType.ClrType == typeof(ApplicationUser) &&
                fk.DeclaringEntityType.ClrType != typeof(IdentityUserPasskey<Guid>))
                fk.DeleteBehavior = DeleteBehavior.Restrict;

        b.ApplyConfiguration(new PlatformNotificationConfiguration());

        if (b.Model.FindEntityType(typeof(IdentityUserPasskey<Guid>)) is not null)
            b.Entity<IdentityUserPasskey<Guid>>().HasKey(x => x.CredentialId).IsClustered(false);

        b.Entity<Plan>().HasData(
            new Plan { Id = 1, Code = "FREE", Name = "Free", MonthlyPrice = 0, YearlyPrice = 0, MonthlyExpertCredits = 0 },
            new Plan { Id = 2, Code = "PLUS", Name = "Plus", MonthlyPrice = 14.99m, YearlyPrice = 149.99m, MonthlyExpertCredits = 4, AdditionalExpertPrice = 5m, ExpertSessionMinutes = 40, ExpertSharePercent = 70m });
        ModelSeed.Configure(b);
    }

    private static void ConfigureSessionFoundation(ModelBuilder b)
    {
        var request = b.Entity<LearningRequest>();
        request.HasIndex(x => x.LearnerId);
        request.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.EndedByUserId).OnDelete(DeleteBehavior.Restrict);
        request.HasIndex(x => new { x.LearnerId, x.TeacherId, x.SkillId })
            .HasDatabaseName("UX_LearningRequests_ActivePeer")
            .IsUnique().HasFilter("[IsExpertBooking] = 0 AND [EndedAtUtc] IS NULL AND [Status] IN (0, 1)");
        request.ToTable(t => t.HasCheckConstraint("CK_LearningRequest_EndMetadata",
            "([EndedAtUtc] IS NULL AND [EndedByUserId] IS NULL) OR " +
            "([EndedAtUtc] IS NOT NULL AND [EndedByUserId] IS NOT NULL AND [Status] = 1 AND [IsExpertBooking] = 0 " +
            "AND ([EndedByUserId] = [LearnerId] OR [EndedByUserId] = [TeacherId]))"));

        var session = b.Entity<LearningSession>();
        session.HasOne(x => x.LearningRequest).WithMany(x => x.Sessions).HasForeignKey(x => x.LearningRequestId);
        session.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.CancelledByUserId).OnDelete(DeleteBehavior.Restrict);
        session.HasIndex(x => new { x.Status, x.StartsAt });
        session.Property(x => x.RowVersion).IsRowVersion();
        session.ToTable(t =>
        {
            t.HasCheckConstraint("CK_LearningSession_Duration", "[DurationMinutes] > 0");
            t.HasCheckConstraint("CK_LearningSession_Status", "[Status] BETWEEN 0 AND 7");
            t.HasCheckConstraint("CK_LearningSession_CancellationMetadata",
                "([CancelledAtUtc] IS NULL AND [CancelledByUserId] IS NULL AND [CancellationReason] IS NULL) OR " +
                "([Status] = 2 AND [CancelledAtUtc] IS NOT NULL AND [CancelledByUserId] IS NOT NULL " +
                "AND [CancellationReason] IS NOT NULL AND LEN(LTRIM(RTRIM([CancellationReason]))) > 0)");
            t.HasCheckConstraint("CK_LearningSession_CompletionMetadata",
                "([CompletedAtUtc] IS NULL AND ([LearnerCompletedAtUtc] IS NULL OR [TeacherCompletedAtUtc] IS NULL)) OR " +
                "([Status] = 1 AND [CompletedAtUtc] IS NOT NULL " +
                "AND ([LearnerCompletedAtUtc] IS NULL OR [CompletedAtUtc] >= [LearnerCompletedAtUtc]) " +
                "AND ([TeacherCompletedAtUtc] IS NULL OR [CompletedAtUtc] >= [TeacherCompletedAtUtc]))");
            t.HasCheckConstraint("CK_LearningSession_CompletionState",
                "([LearnerCompletedAtUtc] IS NULL AND [TeacherCompletedAtUtc] IS NULL) OR [Status] IN (0, 1)");
        });

        var proposal = b.Entity<SessionScheduleProposal>();
        proposal.HasOne(x => x.LearningSession).WithMany(x => x.ScheduleProposals)
            .HasForeignKey(x => x.LearningSessionId).OnDelete(DeleteBehavior.Restrict);
        proposal.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.ProposedByUserId).OnDelete(DeleteBehavior.Restrict);
        proposal.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.ResolvedByUserId).OnDelete(DeleteBehavior.Restrict);
        proposal.HasIndex(x => new { x.LearningSessionId, x.Revision }).IsUnique();
        proposal.HasIndex(x => x.LearningSessionId).HasDatabaseName("UX_SessionScheduleProposals_Pending")
            .IsUnique().HasFilter("[Status] = 0");
        proposal.ToTable(t =>
        {
            t.HasCheckConstraint("CK_SessionScheduleProposal_Revision", "[Revision] > 0");
            t.HasCheckConstraint("CK_SessionScheduleProposal_Duration", "[DurationMinutes] IN (30, 45, 60, 90)");
            t.HasCheckConstraint("CK_SessionScheduleProposal_Status", "[Status] BETWEEN 0 AND 4");
            t.HasCheckConstraint("CK_SessionScheduleProposal_Resolution",
                "([Status] = 0 AND [ResolvedAtUtc] IS NULL AND [ResolvedByUserId] IS NULL) OR " +
                "([Status] BETWEEN 1 AND 4 AND [ResolvedAtUtc] IS NOT NULL AND [ResolvedAtUtc] >= [CreatedAtUtc] AND " +
                "(([Status] IN (1, 2) AND [ResolvedByUserId] IS NOT NULL AND [ResolvedByUserId] <> [ProposedByUserId]) OR " +
                "([Status] = 3 AND [ResolvedByUserId] IS NOT NULL AND [ResolvedByUserId] = [ProposedByUserId]) OR [Status] = 4))");
        });
    }
}
