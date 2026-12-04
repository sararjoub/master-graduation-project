using Microsoft.EntityFrameworkCore;
using SkillsSwap.Models;

namespace SkillsSwap.Data;

internal static class ExpertBookingConfiguration
{
    public static void ConfigureExpertBooking(this ModelBuilder model)
    {
        var window = model.Entity<ExpertAvailability>();
        window.ToTable(t => t.HasTrigger("TR_ExpertAvailabilities_Consistency"));
        window.HasOne(x => x.Expert).WithMany().HasForeignKey(x => x.ExpertId).OnDelete(DeleteBehavior.Restrict);
        window.HasIndex(x => new { x.ExpertId, x.DayOfWeek, x.StartsAt }).IsUnique();
        window.Property(x => x.RowVersion).IsRowVersion();
        window.ToTable(t => t.HasCheckConstraint("CK_ExpertAvailability_Day", "[DayOfWeek] BETWEEN 0 AND 6"));

        var booking = model.Entity<ExpertBooking>();
        booking.ToTable(t => t.HasTrigger("TR_ExpertBookings_Consistency"));
        booking.ToTable("ExpertBookings", t => t.HasCheckConstraint("CK_ExpertBooking_Policy",
            "LEN(LTRIM(RTRIM([PolicyVersion]))) > 0 AND [ConfirmationKey] <> '00000000-0000-0000-0000-000000000000'"));
        booking.HasOne(x => x.Session).WithOne().HasForeignKey<ExpertBooking>(x => x.LearningSessionId).OnDelete(DeleteBehavior.Restrict);
        booking.HasOne(x => x.ApprovalEvent).WithMany().HasForeignKey(x => x.ApprovalEventId).OnDelete(DeleteBehavior.Restrict);
        booking.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.LearnerId).OnDelete(DeleteBehavior.Restrict);
        booking.HasOne(x => x.Allocation).WithMany().HasForeignKey(x => new { x.SubscriptionId, x.AllocationStartsAtUtc }).OnDelete(DeleteBehavior.Restrict);
        booking.HasIndex(x => new { x.LearnerId, x.ConfirmationKey }).IsUnique();
        booking.Property(x => x.RowVersion).IsRowVersion();

        var movement = model.Entity<ExpertCreditMovement>();
        movement.ToTable("ExpertCreditMovements", t => t.HasCheckConstraint("CK_ExpertCreditMovement_Kind",
            "([Kind] = 0 AND [ExpertBookingId] IS NULL AND [Quantity] > 0) OR ([Kind] IN (1,2) AND [ExpertBookingId] IS NOT NULL AND [Quantity] = 1)"));
        movement.HasOne(x => x.Booking).WithMany().HasForeignKey(x => x.ExpertBookingId).OnDelete(DeleteBehavior.Restrict);
        movement.HasOne(x => x.Allocation).WithMany().HasForeignKey(x => new { x.SubscriptionId, x.AllocationStartsAtUtc }).OnDelete(DeleteBehavior.Restrict);
        movement.HasIndex(x => new { x.ExpertBookingId, x.Kind }).IsUnique().HasFilter("[ExpertBookingId] IS NOT NULL");
        movement.HasIndex(x => new { x.SubscriptionId, x.AllocationStartsAtUtc }).IsUnique().HasFilter("[Kind] = 0");

        var earning = model.Entity<ExpertEarning>();
        earning.HasKey(x => x.ExpertBookingId);
        earning.HasOne(x => x.Booking).WithOne().HasForeignKey<ExpertEarning>(x => x.ExpertBookingId).OnDelete(DeleteBehavior.Restrict);
        earning.Property(x => x.Amount).HasPrecision(10, 2);
        earning.Property(x => x.RowVersion).IsRowVersion();
        earning.ToTable("ExpertEarnings", t => t.HasCheckConstraint("CK_ExpertEarning_Settlement",
            "[Amount] > 0 AND [Currency] = 'USD' AND (([State] = 0 AND [SettledAtUtc] IS NULL) OR ([State] IN (1,2) AND [SettledAtUtc] IS NOT NULL AND [SettledAtUtc] >= [CreatedAtUtc]))"));

        var indicator = model.Entity<ExpertAttendanceIndicator>();
        indicator.ToTable(t => t.HasTrigger("TR_ExpertAttendanceIndicators_Consistency"));
        indicator.HasKey(x => new { x.ExpertBookingId, x.ParticipantId, x.Kind, x.Source });
        indicator.HasOne(x => x.Booking).WithMany().HasForeignKey(x => x.ExpertBookingId).OnDelete(DeleteBehavior.Restrict);
        indicator.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.ParticipantId).OnDelete(DeleteBehavior.Restrict);
        indicator.ToTable("ExpertAttendanceIndicators", t => t.HasCheckConstraint("CK_ExpertAttendanceIndicator_Kind",
            "([Source] = 0 AND [Kind] = 0) OR ([Source] = 1 AND [Kind] IN (1,2)) OR ([Source] = 2 AND [Kind] BETWEEN 0 AND 2)"));

        var dispute = model.Entity<ExpertDispute>();
        dispute.ToTable(t => t.HasTrigger("TR_ExpertDisputes_Consistency"));
        dispute.HasKey(x => x.ExpertBookingId);
        dispute.HasOne(x => x.Booking).WithOne().HasForeignKey<ExpertDispute>(x => x.ExpertBookingId).OnDelete(DeleteBehavior.Restrict);
        dispute.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.LearnerSubmitterId).OnDelete(DeleteBehavior.Restrict);
        dispute.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.OpenedByAdministratorId).OnDelete(DeleteBehavior.Restrict);
        dispute.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.ReviewedByAdministratorId).OnDelete(DeleteBehavior.Restrict);
        dispute.Property(x => x.RowVersion).IsRowVersion();
        dispute.ToTable("ExpertDisputes", t => t.HasCheckConstraint("CK_ExpertDispute_Decision",
            "LEN(LTRIM(RTRIM([Reason]))) > 0 AND (([LearnerSubmitterId] IS NULL AND [OpenedByAdministratorId] IS NOT NULL) OR ([LearnerSubmitterId] IS NOT NULL AND [OpenedByAdministratorId] IS NULL)) AND " +
            "(([Decision] = 0 AND [DecidedAtUtc] IS NULL AND [ReviewedByAdministratorId] IS NULL AND [DecisionReason] IS NULL) OR " +
            "([Decision] BETWEEN 1 AND 3 AND [DecidedAtUtc] IS NOT NULL AND [DecidedAtUtc] >= [SubmittedAtUtc] AND [ReviewedByAdministratorId] IS NOT NULL AND [DecisionReason] IS NOT NULL AND LEN(LTRIM(RTRIM([DecisionReason]))) > 0))"));
    }
}
