using System.Globalization;

namespace SkillsSwap.Services;

public static class JordanTime
{
    public const string Id = "Asia/Amman";
    public const string WindowsId = "Jordan Standard Time";

    private static readonly TimeZoneInfo Zone =
        TimeZoneInfo.TryFindSystemTimeZoneById(Id, out var zone)
            ? zone : TimeZoneInfo.FindSystemTimeZoneById(WindowsId);

    public static bool IsJordan(string? id) => id is Id or WindowsId;

    public static DateTimeOffset Local(DateTimeOffset instant) => TimeZoneInfo.ConvertTime(instant, Zone);

    public static DateTimeOffset Local(DateTime utc) =>
        Local(new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)));

    public static bool TryToUtc(DateTime wallTime, out DateTime utc)
    {
        wallTime = DateTime.SpecifyKind(wallTime, DateTimeKind.Unspecified);
        utc = default;
        if (Zone.IsInvalidTime(wallTime) || Zone.IsAmbiguousTime(wallTime)) return false;
        utc = TimeZoneInfo.ConvertTimeToUtc(wallTime, Zone);
        return true;
    }

    public static (DateTime Start, DateTime End) DayBoundsUtc(DateTime utc)
    {
        var day = Local(utc).Date;
        return (DayStartUtc(day), DayStartUtc(day.AddDays(1)));
    }

    public static DateTime DayStartUtc(DateTime day)
    {
        var midnight = DateTime.SpecifyKind(day.Date, DateTimeKind.Unspecified);
        while (Zone.IsInvalidTime(midnight)) midnight = midnight.AddMinutes(1);
        if (Zone.IsAmbiguousTime(midnight))
            return new DateTimeOffset(midnight, Zone.GetAmbiguousTimeOffsets(midnight).Max()).UtcDateTime;
        return TimeZoneInfo.ConvertTimeToUtc(midnight, Zone);
    }

    public static string Format(DateTime utc) => Local(utc).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
    public static string Format(DateTimeOffset instant) =>
        Local(instant).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
}
