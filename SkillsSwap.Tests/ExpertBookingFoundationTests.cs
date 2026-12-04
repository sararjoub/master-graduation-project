using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SkillsSwap.Models;
using SkillsSwap.Services;

namespace SkillsSwap.Tests;

public sealed partial class SqlServerPhase04Tests
{
    [Fact]
    public void Shared_availability_rejects_overlaps_and_dst_gaps()
    {
        ExpertAvailability Window(int start, int end) => new()
        {
            DayOfWeek = DayOfWeek.Monday, StartsAt = new(start, 0), EndsAt = new(end, 0),
            TimeZoneId = "America/New_York"
        };
        Assert.True(ExpertAvailabilityRules.IsValid([Window(9, 10), Window(10, 11)]));
        Assert.False(ExpertAvailabilityRules.IsValid([Window(9, 11), Window(10, 12)]));
        Assert.False(ExpertAvailabilityRules.IsValid([Window(11, 10)]));
        Assert.False(ExpertAvailabilityRules.TryToUtc("America/New_York", new(2026, 3, 8), new(2, 30), out _));
        Assert.False(ExpertAvailabilityRules.TryToUtc("America/New_York", new(2026, 11, 1), new(1, 30), out _));
        Assert.True(ExpertAvailabilityRules.TryToUtc("Asia/Amman", new(2026, 3, 8), new(10, 0), out var utc));
        Assert.Equal(7, utc.Hour);
    }

    [Fact]
    public void Upgraded_terms_keep_prior_periods_and_original_purchase()
    {
        var term = new Subscription
        {
            StartsAtUtc = new DateTime(2024, 1, 31, 0, 0, 0, DateTimeKind.Utc),
            EndsAtUtc = new DateTime(2025, 1, 31, 0, 0, 0, DateTimeKind.Utc),
            PurchasedMonthlyCredits = 2, ExpertCreditsUpgradedAtUtc = new DateTime(2024, 2, 29, 0, 0, 0, DateTimeKind.Utc)
        };
        var periods = SubscriptionTerms.CreditPeriods(term.StartsAtUtc, term.EndsAtUtc, term.EndsAtUtc).ToArray();
        Assert.Equal(12, periods.Length);
        Assert.Equal(new DateTime(2024, 2, 29), periods[0].End);
        Assert.Equal(2, SubscriptionTerms.CreditsForPeriod(term, periods[0].End));
        Assert.All(periods.Skip(1), p => Assert.Equal(4, SubscriptionTerms.CreditsForPeriod(term, p.End)));
        Assert.Equal(2, term.PurchasedMonthlyCredits);
    }

    [SqlServerPhase04Fact]
    public Task Expert_session_and_credit_ledger_are_atomic_and_idempotent() =>
        VerifyExpertLedgerAsync(expiredAllocation: false);

    [SqlServerPhase04Fact]
    public Task Verified_nonattendance_after_expiry_voids_earnings_without_replacing_credit() =>
        VerifyExpertLedgerAsync(expiredAllocation: true);

    [SqlServerPhase04Fact]
    public async Task Booking_trigger_rejects_mismatched_associations_without_partial_writes()
    {
        foreach (var mismatch in new[] { "learner", "teacher", "skill", "allocation", "timing" })
            await VerifyExpertLedgerAsync(expiredAllocation: false, mismatch);
    }

    private static async Task VerifyExpertLedgerAsync(bool expiredAllocation, string? mismatch = null)
    {
        await using var sql = await OpenAsync(currentSchema: true);
        await using var db = Context(sql);
        await using var transaction = await db.Database.BeginTransactionAsync();
        var learner = Guid.NewGuid();
        var expert = Guid.NewGuid();
        var outsider = Guid.NewGuid();
        db.Users.AddRange(Member(learner), Member(expert), Member(outsider));
        var plan = await db.Plans.SingleAsync(x => x.Code == SubscriptionTerms.Plus);
        var skill = await db.Skills.Select(x => x.Id).FirstAsync();
        var clock = new SessionTestClock(new DateTimeOffset(2092, 1, 2, 0, 0, 0, TimeSpan.Zero));
        var now = clock.GetUtcNow();
        var application = new ExpertApplication { UserId = expert, SkillId = skill, Status = ExpertApplicationStatus.Approved,
            Experience = "Integration test", TeachingApproach = "Integration test", SubmittedAtUtc = now.UtcDateTime };
        var subscription = new Subscription { PlanId = plan.Id, UserId = mismatch == "allocation" ? outsider : learner, Status = SubscriptionStatus.Active,
            StartsAtUtc = now.UtcDateTime.AddDays(-1), EndsAtUtc = now.UtcDateTime.AddDays(40),
            BillingPeriod = BillingPeriod.Monthly, PurchasedMonthlyCredits = 4 };
        var allocation = new ExpertCreditAllocation { Subscription = subscription, StartsAtUtc = subscription.StartsAtUtc,
            EndsAtUtc = now.UtcDateTime.AddDays(20), Allocated = 4, Remaining = 1 };
        var session = new LearningSession { LearningRequest = new LearningRequest { LearnerId = learner, TeacherId = mismatch == "teacher" ? outsider : expert,
            SkillId = mismatch == "skill" ? await db.Skills.Where(s => s.Id != skill).Select(s => s.Id).FirstAsync() : skill,
            Status = RequestStatus.Accepted, IsExpertBooking = true, CreatedAtUtc = now.UtcDateTime },
            StartsAt = mismatch == "timing" ? new DateTimeOffset(allocation.EndsAtUtc).AddMinutes(-20) : now.AddHours(3),
            DurationMinutes = 40, CreatedAtUtc = now };
        db.AddRange(application, allocation, session, new Payment { Subscription = subscription, Provider = "Synthetic",
            ProviderReference = Guid.NewGuid().ToString(), Amount = 14.99m, Status = PaymentStatus.Paid });
        await db.SaveChangesAsync();

        var revision = new ExpertApplicationRevision { ExpertApplicationId = application.Id, RevisionNumber = 1,
            SubmittedByUserId = expert, Experience = "Integration test", TeachingApproach = "Integration test", SubmittedAtUtc = now.UtcDateTime };
        db.Add(revision);
        await db.SaveChangesAsync();
        application.CurrentRevisionNumber = 1;
        var approval = new ExpertApplicationEvent { ExpertApplicationId = application.Id, RevisionId = revision.Id,
            Type = ExpertApplicationEventType.Approved, PreviousStatus = ExpertApplicationStatus.UnderReview,
            NewStatus = ExpertApplicationStatus.Approved, ActorUserId = expert, CreatedAtUtc = now.UtcDateTime };
        db.Add(approval);
        await db.SaveChangesAsync();
        var booking = new ExpertBooking { LearningSessionId = session.Id, ApprovalEventId = approval.Id,
            LearnerId = mismatch == "learner" ? outsider : learner, ConfirmationKey = Guid.NewGuid(), ConfirmedAtUtc = now, PolicyVersion = "08B-test",
            SubscriptionId = subscription.Id, AllocationStartsAtUtc = allocation.StartsAtUtc };
        db.Add(booking);
        if (mismatch is not null)
        {
            var error = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
            Assert.Contains(Assert.IsType<SqlException>(error.GetBaseException()).Errors.Cast<SqlError>(),
                sqlError => sqlError.Number == 51012);
            if (transaction.GetDbTransaction().Connection is not null)
                await transaction.RollbackAsync();

            await using var verification = Context(sql);
            Assert.False(await verification.LearningSessions.AnyAsync(x => x.Id == session.Id));
            Assert.False(await verification.LearningRequests.AnyAsync(x => x.Id == session.LearningRequestId));
            Assert.False(await verification.Set<ExpertBooking>().AnyAsync(x => x.LearningSessionId == session.Id));
            Assert.False(await verification.Set<ExpertCreditMovement>().AnyAsync(x => x.SubscriptionId == subscription.Id));
            Assert.False(await verification.Set<ExpertEarning>().AnyAsync(x => x.Booking.LearningSessionId == session.Id));
            return;
        }
        await db.SaveChangesAsync();
        var ledger = new ExpertBookingLedger(db, new PeerSessionService(db, clock), clock, Options.Create(new ExpertBookingOptions()));
        Assert.True(await ledger.TryRecordNewBookingAsync(booking.Id, learner, default));
        Assert.False(await ledger.TryRecordNewBookingAsync(booking.Id, learner, default));
        Assert.True(await ExpertBookingRules.HasConflictAsync(db, expert, Guid.NewGuid(), session.StartsAt.AddMinutes(39), 40, 0, default));
        Assert.False(await ExpertBookingRules.HasConflictAsync(db, expert, Guid.NewGuid(), session.StartsAt.AddMinutes(40), 40, 0, default));
        Assert.Equal(0, await db.Set<ExpertCreditAllocation>().AsNoTracking()
            .Where(x => x.SubscriptionId == subscription.Id).Select(x => x.Remaining).SingleAsync());
        var earning = await db.Set<ExpertEarning>().SingleAsync(x => x.ExpertBookingId == booking.Id);
        Assert.Equal(2.50m, earning.Amount);
        Assert.Equal(ExpertEarningState.Pending, earning.State);
        application.Status = ExpertApplicationStatus.Revoked;
        await db.SaveChangesAsync();
        Assert.Equal(approval.Id, await db.Set<ExpertBooking>().Where(b => b.Id == booking.Id)
            .Select(b => b.ApprovalEventId).SingleAsync());
        if (expiredAllocation)
        {
            clock.Now = new DateTimeOffset(allocation.EndsAtUtc, TimeSpan.Zero);
            db.Add(new ExpertCreditAllocation { SubscriptionId = subscription.Id, StartsAtUtc = allocation.EndsAtUtc,
                EndsAtUtc = subscription.EndsAtUtc, Allocated = 4, Remaining = 4 });
            var administrator = Guid.NewGuid();
            db.Users.Add(Member(administrator));
            var adminRole = await db.Roles.SingleAsync(role => role.NormalizedName == "ADMIN");
            db.UserRoles.Add(new() { UserId = administrator, RoleId = adminRole.Id });
            db.Add(new ExpertDispute { ExpertBookingId = booking.Id, OpenedByAdministratorId = administrator,
                SubmittedAtUtc = clock.Now, Reason = "Attendance review",
                Decision = ExpertDisputeDecision.ExpertAbsent, DecidedAtUtc = clock.Now,
                ReviewedByAdministratorId = administrator, DecisionReason = "Expert nonattendance established." });
        }
        else
        {
            session.Status = SessionStatus.Cancelled;
            session.CancelledByUserId = expert;
            session.CancelledAtUtc = now;
            session.CancellationReason = "Expert is unavailable.";
        }
        await db.SaveChangesAsync();
        Assert.True(await ledger.TryResolveFailedBookingAsync(booking.Id, learner, default));
        Assert.False(await ledger.TryResolveFailedBookingAsync(booking.Id, learner, default));
        var balances = await db.Set<ExpertCreditAllocation>().AsNoTracking().Where(x => x.SubscriptionId == subscription.Id)
            .OrderBy(x => x.StartsAtUtc).Select(x => x.Remaining).ToListAsync();
        Assert.Equal(expiredAllocation ? new[] { 0, 4 } : [1], balances);
        Assert.Equal(expiredAllocation ? 1 : 2,
            await db.Set<ExpertCreditMovement>().CountAsync(x => x.ExpertBookingId == booking.Id));
        Assert.Equal(ExpertEarningState.Voided, earning.State);
        await transaction.RollbackAsync();
        Assert.False(await db.Set<ExpertBooking>().AnyAsync(x => x.Id == booking.Id));
    }
}

