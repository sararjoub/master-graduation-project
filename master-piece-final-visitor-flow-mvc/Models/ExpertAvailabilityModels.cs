using System.ComponentModel.DataAnnotations;

namespace SkillsSwap.Models;

public sealed class ExpertAvailabilityInput
{
    [Range(1, int.MaxValue)] public int? WindowId { get; set; }
    [Required, StringLength(64)] public string Version { get; set; } = "";
    [Required, StringLength(60)] public string TimeZoneId { get; set; } = Services.JordanTime.Id;
    [Required] public DayOfWeek? Day { get; set; }
    [Required, StringLength(5)] public string Start { get; set; } = "";
    [Required, StringLength(5)] public string End { get; set; } = "";
}

public sealed record ExpertAvailabilityPage(
    IReadOnlyList<ExpertAvailability> Windows, string Version, ExpertAvailabilityInput Input);

public sealed record ExpertBookingSlot(DateTimeOffset StartsAtUtc, DateTimeOffset EndsAtUtc);
