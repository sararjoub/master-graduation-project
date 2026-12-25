using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using SkillsSwap.Data;
using SkillsSwap.Models;
using Kind = SkillsSwap.Models.NotificationKind;

namespace SkillsSwap.Services;

// Only called at existing successful workflow save points. Capture before EF clears original values,
// then materialize database-generated keys and create notifications inside the same transaction.
internal static class NotificationWorkflow
{
    internal static async Task SaveWithNotificationsAsync(this ApplicationDbContext db,
        CancellationToken ct = default, Guid? actor = null)
    {
        if (!db.NotificationsEnabled)
        {
            await db.SaveChangesAsync(ct);
            return;
        }

        var changes = db.ChangeTracker.Entries().Where(ShouldObserve).ToArray();
        if (changes.Length == 0)
        {
            await db.SaveChangesAsync(ct);
            return;
        }

        // Track original state separately because SaveChanges accepts the tracked entries.
        var observed = changes.Select(entry => (entry.Entity, Added: entry.State == EntityState.Added)).ToArray();
        await using var transaction = db.Database.IsRelational() && db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(ct) : null;
        var writer = new NotificationWriter(db);
        await db.SaveChangesAsync(ct);
        foreach (var (entity, added) in observed)
        {
            switch (entity)
            {
                case LearningRequest request:
                    await RequestAsync(writer, request, added ? Kind.RequestReceived : Kind.RelationshipEnded,
                        added || actor == request.LearnerId ? request.TeacherId : request.LearnerId, ct);
                    break;
                case LearningSession session:
                    await SessionAsync(db, writer, session, added, ct);
                    break;
                case SessionScheduleHistory history:
                    await SessionForHistoryAsync(db, writer, history, ct);
                    break;
                case LearningSessionRequest request:
                    await SessionRequestedAsync(db, writer, request, ct);
                    break;
                case Review review:
                    await ReviewAsync(db, writer, review, ct);
                    break;
                case ExpertApplicationEvent application:
                    await ExpertAsync(db, writer, application, ct);
                    break;
                case ContactMessage contact:
                    await writer.AdminsAsync(new(Kind.ContactReceived, contact.Id.ToString("N"), RelatedGuid: contact.Id), ct);
                    break;
                case Payment payment:
                    await PaymentAsync(db, writer, payment, ct);
                    break;
                case Subscription subscription:
                    await SubscriptionAsync(db, writer, subscription, ct);
                    break;
                case PayPalCheckoutAttempt attempt:
                    await writer.AdminsAsync(new(Kind.AdminPaymentIssue, $"paypal:{attempt.PaymentId}", attempt.PaymentId), ct);
                    break;
                case ExpertDispute dispute:
                    await DisputeAsync(db, writer, dispute, ct);
                    break;
                case MemberAccountStatusHistory history:
                    await writer.MemberAsync(history.MemberId, new(Kind.AccountReinstated, history.Id.ToString()), ct);
                    break;
            }
        }
        await db.SaveChangesAsync(ct);
        if (transaction is not null) await transaction.CommitAsync(ct);
    }

    private static bool Changed(EntityEntry entry, string property) =>
        entry.State == EntityState.Modified && entry.Property(property).IsModified &&
        !Equals(entry.Property(property).OriginalValue, entry.Property(property).CurrentValue);

    private static bool ShouldObserve(EntityEntry entry)
    {
        var added = entry.State == EntityState.Added;
        return entry.Entity switch
        {
            LearningRequest request => !request.IsExpertBooking && (added && request.Status == RequestStatus.Pending ||
                request.EndedAtUtc is not null && Changed(entry, nameof(LearningRequest.EndedAtUtc))),
            LearningSession session => added && session.Status == SessionStatus.Scheduled ||
                session.Status is SessionStatus.Cancelled or SessionStatus.Completed && Changed(entry, nameof(LearningSession.Status)),
            SessionScheduleHistory or LearningSessionRequest or Review or ExpertApplicationEvent or ContactMessage => added,
            Payment payment => payment.Status is PaymentStatus.Paid or PaymentStatus.Failed && Changed(entry, nameof(Payment.Status)),
            Subscription subscription => subscription.Status is SubscriptionStatus.Expired or SubscriptionStatus.Cancelled &&
                Changed(entry, nameof(Subscription.Status)),
            PayPalCheckoutAttempt attempt => attempt.State == PayPalCheckoutState.ManualReview &&
                Changed(entry, nameof(PayPalCheckoutAttempt.State)) || attempt.State == PayPalCheckoutState.AwaitingApproval &&
                attempt.Evidence == PayPalEvidence.Unverified && Changed(entry, nameof(PayPalCheckoutAttempt.Evidence)),
            ExpertDispute dispute => added && dispute.LearnerSubmitterId is not null ||
                dispute.DecidedAtUtc is not null && (added || Changed(entry, nameof(ExpertDispute.DecidedAtUtc))),
            MemberAccountStatusHistory history => added && history.NewStatus == AccountStatus.Active,
            _ => false
        };
    }

    internal static async Task PeerResponseAsync(this ApplicationDbContext db, LearningRequest request,
        RequestStatus status, CancellationToken ct)
    {
        if (!db.NotificationsEnabled) return;
        var kind = status switch
        {
            RequestStatus.Accepted => Kind.RequestAccepted,
            RequestStatus.Declined => Kind.RequestDeclined,
            RequestStatus.Cancelled => Kind.RequestCancelled,
            _ => throw new ArgumentOutOfRangeException(nameof(status))
        };
        await RequestAsync(new(db), request, kind,
            status == RequestStatus.Cancelled ? request.TeacherId : request.LearnerId, ct);
        await db.SaveChangesAsync(ct);
    }

    internal static async Task MemberRegisteredAsync(this ApplicationDbContext db, Guid member, CancellationToken ct)
    {
        if (!db.NotificationsEnabled) return;
        if (!await NotificationWriter.Eligible(db, "MEMBER").AnyAsync(u => u.Id == member && u.IsProfileComplete, ct)) return;
        await new NotificationWriter(db).AdminsAsync(new(Kind.RegistrationCompleted, member.ToString("N"), RelatedGuid: member), ct);
        await db.SaveChangesAsync(ct);
    }

    private static Task RequestAsync(NotificationWriter writer, LearningRequest request, Kind kind, Guid recipient, CancellationToken ct) =>
        writer.MemberAsync(recipient, new(kind, request.Id.ToString(), request.Id, SkillId: request.SkillId), ct);

    private static async Task SessionAsync(ApplicationDbContext db, NotificationWriter writer,
        LearningSession session, bool added, CancellationToken ct)
    {
        var request = await db.LearningRequests.AsNoTracking().SingleAsync(r => r.Id == session.LearningRequestId, ct);
        var expert = request.IsExpertBooking;
        if (added)
        {
            var kind = expert ? Kind.ExpertBookingConfirmed : Kind.SessionScheduled;
            var item = SessionEvent(kind, session, request.SkillId);
            await writer.MemberAsync(request.LearnerId, item, ct);
            if (expert) await writer.MemberAsync(request.TeacherId, item, ct);
        }
        else if (session.Status == SessionStatus.Cancelled)
        {
            var item = SessionEvent(expert ? Kind.ExpertBookingCancelled : Kind.SessionCancelled, session, request.SkillId);
            await writer.MemberAsync(request.LearnerId, item, ct);
            if (expert) await writer.MemberAsync(request.TeacherId, item, ct);
        }
        else if (session.CompletedAtUtc is not null)
        {
            await writer.MemberAsync(request.TeacherId,
                SessionEvent(expert ? Kind.ExpertBookingCompleted : Kind.SessionCompleted, session, request.SkillId, showTime: false), ct);
            await writer.MemberAsync(request.LearnerId,
                SessionEvent(expert ? Kind.ExpertReviewReady : Kind.ReviewReady, session, request.SkillId, showTime: false), ct);
        }
    }

    internal static NotificationEvent SessionEvent(Kind kind, LearningSession session, int skill,
        string? key = null, bool showTime = true) =>
        new(kind, key ?? session.Id.ToString(), session.Id, SkillId: skill, OccursAt: showTime ? session.StartsAt.ToUniversalTime() : null);

    private static async Task SessionForHistoryAsync(ApplicationDbContext db, NotificationWriter writer,
        SessionScheduleHistory history, CancellationToken ct)
    {
        var session = await db.LearningSessions.Include(s => s.LearningRequest).AsNoTracking()
            .SingleAsync(s => s.Id == history.LearningSessionId, ct);
        await writer.MemberAsync(session.LearningRequest.LearnerId,
            SessionEvent(Kind.SessionRescheduled, session, session.LearningRequest.SkillId, history.Id.ToString()), ct);
    }

    private static async Task SessionRequestedAsync(ApplicationDbContext db, NotificationWriter writer,
        LearningSessionRequest request, CancellationToken ct)
    {
        var peer = await db.LearningRequests.AsNoTracking().SingleAsync(r => r.Id == request.LearningRequestId, ct);
        await writer.MemberAsync(peer.TeacherId,
            new(Kind.SessionRequested, request.Id.ToString(), peer.Id, SkillId: peer.SkillId), ct);
    }

    private static async Task ReviewAsync(ApplicationDbContext db, NotificationWriter writer, Review review, CancellationToken ct)
    {
        var target = await db.LearningSessions.Where(s => s.Id == review.LearningSessionId)
            .Select(s => new { s.LearningRequest.SkillId, s.LearningRequest.IsExpertBooking }).SingleAsync(ct);
        await writer.MemberAsync(review.ReviewedUserId,
            new(target.IsExpertBooking ? Kind.ExpertReviewReceived : Kind.ReviewReceived, review.Id.ToString(),
                review.LearningSessionId, SkillId: target.SkillId), ct);
    }

    private static async Task ExpertAsync(ApplicationDbContext db, NotificationWriter writer, ExpertApplicationEvent change, CancellationToken ct)
    {
        var application = await db.ExpertApplications.AsNoTracking().SingleAsync(a => a.Id == change.ExpertApplicationId, ct);
        var kind = change.Type switch
        {
            ExpertApplicationEventType.Submitted or ExpertApplicationEventType.Resubmitted => Kind.ExpertSubmitted,
            ExpertApplicationEventType.NeedsInformation => Kind.ExpertNeedsInformation,
            ExpertApplicationEventType.Approved => Kind.ExpertApproved,
            ExpertApplicationEventType.Rejected => Kind.ExpertRejected,
            ExpertApplicationEventType.Withdrawn => Kind.ExpertWithdrawn,
            ExpertApplicationEventType.Revoked => Kind.ExpertRevoked,
            _ => throw new ArgumentOutOfRangeException(nameof(change))
        };
        var item = new NotificationEvent(kind, change.Id.ToString(), application.Id, SkillId: application.SkillId);
        await writer.MemberAsync(application.UserId, item, ct);
        if (kind == Kind.ExpertSubmitted) await writer.AdminsAsync(item with { Kind = Kind.ExpertReviewPending }, ct);
    }

    private static async Task PaymentAsync(ApplicationDbContext db, NotificationWriter writer, Payment payment, CancellationToken ct)
    {
        var subscription = await db.Subscriptions.AsNoTracking().Where(s => s.Id == payment.SubscriptionId &&
            s.Plan.Code == SubscriptionTerms.Plus).SingleOrDefaultAsync(ct);
        if (subscription is null) return;
        if (payment.Status == PaymentStatus.Failed)
        {
            var issue = new NotificationEvent(Kind.PaymentFailed, $"failed:{payment.Id}", payment.Id);
            await writer.MemberAsync(subscription.UserId, issue, ct);
            await writer.AdminsAsync(issue with { Kind = Kind.AdminPaymentIssue }, ct);
        }
        else if (subscription.Status == SubscriptionStatus.Active && payment.Amount > 0)
        {
            var renewed = subscription.StartsAtUtc > db.NotificationClock.GetUtcNow().UtcDateTime;
            await writer.MemberAsync(subscription.UserId,
                new(renewed ? Kind.PlusRenewed : Kind.PlusActivated, payment.Id.ToString(), subscription.Id), ct);
            await writer.AdminsAsync(new(Kind.AdminPlusPayment, payment.Id.ToString(), payment.Id), ct);
        }
    }

    private static async Task SubscriptionAsync(ApplicationDbContext db, NotificationWriter writer, Subscription subscription, CancellationToken ct)
    {
        var paid = await db.Subscriptions.Where(s => s.Id == subscription.Id && s.Plan.Code == SubscriptionTerms.Plus &&
            db.Payments.Any(p => p.SubscriptionId == s.Id && p.Status == PaymentStatus.Paid && p.Amount > 0)).AnyAsync(ct);
        if (!paid) return; // Failed checkout also cancels its pending subscription.
        var kind = subscription.Status == SubscriptionStatus.Expired ? Kind.PlusExpired : Kind.PlusCancelled;
        if (kind == Kind.PlusExpired)
        {
            var now = db.NotificationClock.GetUtcNow().UtcDateTime;
            if (subscription.EndsAtUtc < now.AddDays(-1) ||
                await PlusEntitlement.Active(db, now).AnyAsync(s => s.UserId == subscription.UserId, ct)) return;
        }
        await writer.MemberAsync(subscription.UserId, new(kind, subscription.Id.ToString(), subscription.Id), ct);
    }

    private static async Task DisputeAsync(ApplicationDbContext db, NotificationWriter writer, ExpertDispute dispute, CancellationToken ct)
    {
        var booking = await db.Set<ExpertBooking>().AsNoTracking().Where(b => b.Id == dispute.ExpertBookingId)
            .Select(b => new { b.LearnerId, b.Session.LearningRequest.TeacherId, b.Session.LearningRequest.SkillId, b.LearningSessionId })
            .SingleAsync(ct);
        var key = dispute.ExpertBookingId.ToString();
        if (dispute.DecidedAtUtc is null)
            await writer.AdminsAsync(new(Kind.ExpertDisputeOpened, key, dispute.ExpertBookingId, SkillId: booking.SkillId), ct);
        else
        {
            var item = new NotificationEvent(Kind.ExpertDisputeResolved, key, booking.LearningSessionId, SkillId: booking.SkillId);
            await writer.MemberAsync(booking.LearnerId, item, ct);
            await writer.MemberAsync(booking.TeacherId, item, ct);
        }
    }
}

