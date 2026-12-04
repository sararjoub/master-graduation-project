using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SkillsSwap.Data;
using SkillsSwap.Models;

namespace SkillsSwap.Services;

/// <summary>Transaction primitives for expert booking. The caller owns the enclosing transaction.</summary>
public sealed class ExpertBookingLedger(ApplicationDbContext db, PeerSessionService locks, TimeProvider clock, IOptions<ExpertBookingOptions> options)
{
    public async Task<bool> TryRecordNewBookingAsync(long bookingId, Guid learner, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Recording a booking requires a transaction.");
        var compensation = options.Value.IncludedCompensation;

        var now = clock.GetUtcNow();
        if (!await locks.LockAsync($"SkillSwap:Subscription:{learner:D}", ct)) return false;
        var booking = await db.Set<ExpertBooking>().AsNoTracking().SingleOrDefaultAsync(b =>
            b.Id == bookingId && b.LearnerId == learner &&
            PlusEntitlement.Active(db, now.UtcDateTime).Any(s => s.Id == b.SubscriptionId && s.UserId == learner) &&
            b.Allocation.StartsAtUtc <= now.UtcDateTime && b.Allocation.EndsAtUtc > now.UtcDateTime, ct);
        if (booking is null || await db.Set<ExpertCreditMovement>().AnyAsync(m =>
            m.ExpertBookingId == bookingId && m.Kind == ExpertCreditMovementKind.Deduction, ct)) return false;

        var updated = await db.Set<ExpertCreditAllocation>().Where(c =>
            c.SubscriptionId == booking.SubscriptionId && c.StartsAtUtc == booking.AllocationStartsAtUtc && c.Remaining > 0)
            .ExecuteUpdateAsync(setters => setters.SetProperty(c => c.Remaining, c => c.Remaining - 1), ct);
        if (updated != 1) return false;

        db.Add(new ExpertCreditMovement { ExpertBookingId = bookingId, SubscriptionId = booking.SubscriptionId,
            AllocationStartsAtUtc = booking.AllocationStartsAtUtc, Kind = ExpertCreditMovementKind.Deduction, Quantity = 1, CreatedAtUtc = now });
        db.Add(new ExpertEarning { ExpertBookingId = bookingId, Amount = compensation, CreatedAtUtc = now });
        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<bool> TryResolveFailedBookingAsync(long bookingId, Guid learner, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Restoring a booking credit requires a transaction.");
        if (!await locks.LockAsync($"SkillSwap:Subscription:{learner:D}", ct)) return false;

        var booking = await db.Set<ExpertBooking>().AsNoTracking().Include(b => b.Allocation)
            .SingleOrDefaultAsync(b => b.Id == bookingId && b.LearnerId == learner &&
                ((b.Session.Status == SessionStatus.Cancelled &&
                  b.Session.CancelledByUserId == b.Session.LearningRequest.TeacherId) ||
                 db.Set<ExpertDispute>().Any(d => d.ExpertBookingId == b.Id &&
                     d.Decision == ExpertDisputeDecision.ExpertAbsent)), ct);
        if (booking is null) return false;

        var moves = db.Set<ExpertCreditMovement>().Where(m => m.ExpertBookingId == bookingId);
        if (!await moves.AnyAsync(m => m.Kind == ExpertCreditMovementKind.Deduction, ct) ||
            await moves.AnyAsync(m => m.Kind == ExpertCreditMovementKind.Restoration, ct)) return false;

        var earning = await db.Set<ExpertEarning>().SingleOrDefaultAsync(e => e.ExpertBookingId == bookingId, ct);
        if (earning is null || earning.State != ExpertEarningState.Pending) return false;
        var now = clock.GetUtcNow();
        var allocationCurrent = booking.Allocation.StartsAtUtc <= now.UtcDateTime && now.UtcDateTime < booking.Allocation.EndsAtUtc;
        if (allocationCurrent)
        {
            var restored = await db.Set<ExpertCreditAllocation>().Where(c =>
                c.SubscriptionId == booking.SubscriptionId && c.StartsAtUtc == booking.AllocationStartsAtUtc && c.Remaining < c.Allocated)
                .ExecuteUpdateAsync(setters => setters.SetProperty(c => c.Remaining, c => c.Remaining + 1), ct);
            if (restored != 1) return false;
            db.Add(new ExpertCreditMovement
            {
                ExpertBookingId = booking.Id, SubscriptionId = booking.SubscriptionId,
                AllocationStartsAtUtc = booking.AllocationStartsAtUtc, Kind = ExpertCreditMovementKind.Restoration,
                Quantity = 1, CreatedAtUtc = now
            });
        }
        earning.State = ExpertEarningState.Voided;
        earning.SettledAtUtc = now;
        await db.SaveChangesAsync(ct);
        return true;
    }
}
