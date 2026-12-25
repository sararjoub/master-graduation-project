using System.Globalization;
using Microsoft.AspNetCore.WebUtilities;
using SkillsSwap.Models;
using Kind = SkillsSwap.Models.NotificationKind;

namespace SkillsSwap.Services;

public sealed record NotificationRow(long Id, string Title, string Description, string Icon,
    DateTimeOffset CreatedAtUtc, bool Unread);
public sealed record NotificationPage(string Root, string Language, string Theme, string Wave, bool IsAdmin,
    bool UnreadOnly, NotificationKind? Kind, int Page, bool HasMore, IReadOnlyList<NotificationRow> Rows,
    IReadOnlyList<(NotificationKind Kind, string Title)> Types);

public static class NotificationText
{
    private static readonly IReadOnlyDictionary<NotificationKind, (string En, string Ar, string Body, string BodyAr, string Icon)> Copy =
        new Dictionary<NotificationKind, (string, string, string, string, string)>
        {
            [Kind.RequestReceived] = ("New learning request", "طلب تعلّم جديد", "A learner sent you a request.", "أرسل إليك متعلّم طلبًا.", "users"),
            [Kind.RequestAccepted] = ("Learning request accepted", "تم قبول طلب التعلّم", "Your teaching partner accepted your request.", "وافق شريك التعلّم على طلبك.", "users"),
            [Kind.RequestDeclined] = ("Learning request declined", "تم رفض طلب التعلّم", "Your teaching partner declined the request.", "رفض شريك التعلّم الطلب.", "users"),
            [Kind.RequestCancelled] = ("Learning request cancelled", "تم إلغاء طلب التعلّم", "The learner cancelled this request.", "ألغى المتعلّم الطلب.", "users"),
            [Kind.RelationshipEnded] = ("Learning relationship ended", "انتهت علاقة التعلّم", "Your partner ended this learning relationship.", "أنهى شريكك علاقة التعلّم.", "users"),
            [Kind.SessionRequested] = ("Scheduling requested", "طلب جدولة جلسة", "A learner asked you to schedule a session.", "طلب منك متعلّم جدولة جلسة.", "calendar"),
            [Kind.SessionScheduled] = ("Session confirmed", "تم تأكيد الجلسة", "Your teacher scheduled a session.", "جدول معلّمك جلسة جديدة.", "calendar"),
            [Kind.SessionRescheduled] = ("Session rescheduled", "تغيّر موعد الجلسة", "Your session has a new schedule.", "تم تعديل موعد جلستك.", "calendar"),
            [Kind.SessionCancelled] = ("Session cancelled", "تم إلغاء الجلسة", "Your teacher cancelled the scheduled session.", "ألغى معلّمك الجلسة المجدولة.", "calendar"),
            [Kind.SessionReminder] = ("Learning session soon", "جلسة التعلّم قريبة", "Your session starts within 30 minutes.", "تبدأ جلستك خلال 30 دقيقة.", "calendar"),
            [Kind.MeetingReady] = ("Meeting access is open", "أصبح دخول الاجتماع متاحًا", "Open the meeting page to join during the scheduled window.", "افتح صفحة الاجتماع للانضمام خلال الوقت المتاح.", "video"),
            [Kind.SessionCompleted] = ("Learning session completed", "اكتملت جلسة التعلّم", "The platform recorded your session as complete.", "سجّلت المنصة اكتمال جلستك.", "calendar"),
            [Kind.ReviewReady] = ("You can rate your session", "يمكنك تقييم جلستك", "Your session is complete. Rate your teaching partner.", "اكتملت جلستك. يمكنك تقييم معلّمك.", "star"),
            [Kind.ReviewReceived] = ("New session rating", "تقييم جديد للجلسة", "A learner rated a completed session with you.", "قيّم متعلّم جلسة مكتملة معك.", "star"),
            [Kind.ExpertReviewReceived] = ("New expert session rating", "تقييم جديد لجلسة الخبير", "A learner rated a completed expert session with you.", "قيّم متعلّم جلسة خبرة مكتملة معك.", "star"),
            [Kind.ExpertBookingConfirmed] = ("Expert booking confirmed", "تم تأكيد حجز الخبير", "Your expert session is on the schedule.", "أُضيفت جلسة الخبير إلى جدولك.", "badge"),
            [Kind.ExpertBookingCancelled] = ("Expert booking cancelled", "تم إلغاء حجز الخبير", "The scheduled expert session was cancelled.", "تم إلغاء جلسة الخبير المجدولة.", "badge"),
            [Kind.ExpertBookingCompleted] = ("Expert session completed", "اكتملت جلسة الخبير", "The platform recorded your expert session as complete.", "سجّلت المنصة اكتمال جلسة الخبير.", "badge"),
            [Kind.ExpertReviewReady] = ("You can rate your expert", "يمكنك تقييم الخبير", "Your expert session is complete and ready for review.", "اكتملت جلسة الخبير وأصبح تقييمها متاحًا.", "star"),
            [Kind.ExpertSessionReminder] = ("Expert session soon", "جلسة الخبير قريبة", "Your expert session starts within 30 minutes.", "تبدأ جلسة الخبير خلال 30 دقيقة.", "calendar"),
            [Kind.ExpertSubmitted] = ("Expert application submitted", "تم إرسال طلب اعتماد الخبير", "Your application is awaiting review.", "طلبك بانتظار المراجعة.", "badge"),
            [Kind.ExpertApproved] = ("Expert application approved", "تم اعتمادك خبيرًا", "Your application was approved for this skill.", "تم اعتماد طلبك لهذه المهارة.", "badge"),
            [Kind.ExpertRejected] = ("Expert application rejected", "تم رفض طلب اعتماد الخبير", "Open your application to see its status.", "افتح طلبك للاطّلاع على حالته.", "badge"),
            [Kind.ExpertNeedsInformation] = ("More information requested", "مطلوب معلومات إضافية", "Review your application before submitting an update.", "راجع طلبك قبل إرسال تحديث.", "badge"),
            [Kind.ExpertWithdrawn] = ("Expert application withdrawn", "تم سحب طلب اعتماد الخبير", "Your application was withdrawn.", "تم سحب طلبك.", "badge"),
            [Kind.ExpertRevoked] = ("Expert verification revoked", "أُلغي اعتماد الخبير", "Your verification status changed for this skill.", "تغيّرت حالة اعتمادك لهذه المهارة.", "badge"),
            [Kind.PlusActivated] = ("Plus activated", "تم تفعيل بلس", "Your payment was confirmed and Plus is active.", "تم تأكيد الدفع وتفعيل اشتراك بلس.", "card"),
            [Kind.PlusRenewed] = ("Plus renewal confirmed", "تم تأكيد تجديد بلس", "Your payment covers your next Plus period.", "تأكد دفع اشتراك بلس للفترة القادمة.", "card"),
            [Kind.PlusExpiring] = ("Plus expires soon", "اشتراك بلس يوشك على الانتهاء", "Review the end date in your subscription.", "راجع تاريخ الانتهاء في صفحة اشتراكك.", "card"),
            [Kind.PlusExpired] = ("Plus expired", "انتهى اشتراك بلس", "Your paid membership period has ended.", "انتهت فترة عضويتك المدفوعة.", "card"),
            [Kind.PlusCancelled] = ("Plus cancelled", "تم إلغاء بلس", "Your subscription was cancelled.", "أُلغي اشتراكك.", "card"),
            [Kind.PaymentFailed] = ("Payment needs attention", "تعذّر إتمام الدفع", "Your payment did not complete. Review your subscription.", "لم تكتمل عملية الدفع. راجع صفحة اشتراكك.", "card"),
            [Kind.RegistrationCompleted] = ("New member onboarded", "عضو جديد أكمل التسجيل", "A member confirmed their account and completed their profile.", "أكّد عضو حسابه وأكمل ملفه الشخصي.", "users"),
            [Kind.ExpertReviewPending] = ("Expert application to review", "طلب خبير بانتظار المراجعة", "An application or updated revision is ready for review.", "هناك طلب أو نسخة محدّثة جاهزة للمراجعة.", "badge"),
            [Kind.ContactReceived] = ("New Contact Us message", "رسالة تواصل جديدة", "A message arrived in the Contact Messages inbox.", "وصلت رسالة إلى صندوق رسائل التواصل.", "inbox"),
            [Kind.AdminPlusPayment] = ("Plus payment confirmed", "تم تأكيد دفعة بلس", "A verified payment created or renewed a Plus period.", "تم تأكيد دفعة لتفعيل أو تجديد فترة بلس.", "card"),
            [Kind.AdminPaymentIssue] = ("Payment to review", "دفعة تحتاج إلى مراجعة", "A payment failed or requires manual review.", "تعذّر إتمام دفعة أو تحتاج إلى مراجعة يدوية.", "card"),
            [Kind.ExpertDisputeOpened] = ("Expert booking dispute", "اعتراض على حجز خبير", "An expert session dispute is ready for review.", "هناك اعتراض على جلسة خبير بانتظار المراجعة.", "badge"),
            [Kind.ExpertDisputeResolved] = ("Expert booking dispute resolved", "تم البتّ في اعتراض حجز الخبير", "A decision was recorded for the expert session.", "تم تسجيل قرار بشأن جلسة الخبير.", "badge"),
            [Kind.AccountReinstated] = ("Account access restored", "تمت استعادة الوصول إلى الحساب", "You can use your member account again.", "يمكنك استخدام حسابك مجددًا.", "users")
        };

    public static string Choose(bool ar, string en, string arabic) => ar ? arabic : en;
    public static string Title(NotificationKind kind, bool ar) =>
        Copy.TryGetValue(kind, out var item) ? Choose(ar, item.En, item.Ar) : Choose(ar, "Notification", "إشعار");

    internal static string Relative(DateTimeOffset created, DateTimeOffset now, bool ar)
    {
        var elapsed = now - created;
        if (elapsed.TotalMinutes < 1) return Choose(ar, "Just now", "الآن");
        var culture = CultureInfo.GetCultureInfo(ar ? "ar-JO" : "en-JO");
        if (elapsed.TotalDays >= 7) return JordanTime.Local(created).ToString("dd MMM", culture);
        var (number, one, plural, arabicUnit) = elapsed.TotalDays >= 1
            ? ((int)elapsed.TotalDays, "day", "days", "يوم")
            : elapsed.TotalHours >= 1 ? ((int)elapsed.TotalHours, "hour", "hours", "ساعة")
            : ((int)elapsed.TotalMinutes, "min", "min", "دقيقة");
        return ar ? $"قبل {number} {arabicUnit}" : $"{number} {(number == 1 ? one : plural)} ago";
    }

    internal static NotificationRow Row(PlatformNotification item, bool ar, string? skill)
    {
        var copy = Copy.GetValueOrDefault(item.Kind);
        var body = Choose(ar, copy.Body ?? "Open your notifications for details.", copy.BodyAr ?? "افتح الإشعارات لعرض التفاصيل.");
        if (!string.IsNullOrWhiteSpace(skill)) body += " " + skill + ".";
        if (item.OccursAtUtc is { } time)
            body += " " + JordanTime.Local(time).ToString("dd MMM, HH:mm", CultureInfo.GetCultureInfo(ar ? "ar-JO" : "en-JO"))
                + Choose(ar, " (Jordan time)", " (بتوقيت الأردن)");
        return new(item.Id, Title(item.Kind, ar), body, copy.Icon ?? "bell", item.CreatedAtUtc, item.ReadAtUtc == null);
    }

    internal static string Destination(PlatformNotification item)
    {
        var id = item.RelatedId?.ToString(CultureInfo.InvariantCulture) ?? "";
        var guid = item.RelatedGuid?.ToString("D") ?? "";
        return item.Kind switch
        {
            Kind.RequestReceived or Kind.RequestAccepted or Kind.RequestDeclined or Kind.RequestCancelled or Kind.RelationshipEnded =>
                $"/PeerRequests/Detail?id={id}",
            Kind.SessionRequested => $"/Sessions/Sessions?requestId={id}",
            Kind.SessionScheduled or Kind.SessionRescheduled or Kind.SessionCancelled or Kind.SessionReminder or Kind.SessionCompleted =>
                $"/Sessions/SessionDetails?id={id}",
            Kind.ReviewReady or Kind.ReviewReceived => $"/Sessions/SessionReview?id={id}",
            Kind.MeetingReady => $"/Meetings/{id}",
            Kind.ExpertBookingConfirmed or Kind.ExpertBookingCancelled or Kind.ExpertBookingCompleted or Kind.ExpertReviewReady or
                Kind.ExpertSessionReminder or Kind.ExpertReviewReceived or Kind.ExpertDisputeResolved => "/Sessions/Sessions#expert-sessions",
            Kind.ExpertSubmitted or Kind.ExpertApproved or Kind.ExpertRejected or Kind.ExpertNeedsInformation or
                Kind.ExpertWithdrawn or Kind.ExpertRevoked => $"/ExpertApplications/Details/{id}",
            Kind.PlusActivated or Kind.PlusRenewed or Kind.PlusCancelled or Kind.PlusExpiring or Kind.PlusExpired or Kind.PaymentFailed =>
                "/Membership/Subscription",
            Kind.RegistrationCompleted => $"/Admin/Users/Details?id={guid}",
            Kind.ExpertReviewPending => $"/Admin/ExpertApplications/Details?id={id}",
            Kind.ContactReceived => $"/Admin/ContactMessages/Details?id={guid}",
            Kind.AdminPlusPayment or Kind.AdminPaymentIssue => $"/Admin/Membership/Transactions?id={id}",
            Kind.ExpertDisputeOpened => $"/Admin/ExpertSettlement/Index?bookingId={id}",
            Kind.AccountReinstated => "/Account/Dashboard",
            _ => item.Audience == NotificationAudience.Admin ? "/Admin/Notifications/Index" : "/Notifications/Index"
        };
    }

    public static string WithPreferences(string path, string language, string theme, string wave) =>
        QueryHelpers.AddQueryString(path, new Dictionary<string, string?>
        {
            ["lang"] = language == "ar" ? "ar" : "en",
            ["theme"] = theme == "dark" ? "dark" : "light",
            ["wave"] = wave == "off" ? "off" : "on"
        });
}
