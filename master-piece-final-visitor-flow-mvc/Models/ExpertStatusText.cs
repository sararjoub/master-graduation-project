namespace SkillsSwap.Models;

public static class ExpertStatusText
{
    public static string Label(ExpertApplicationStatus status) => status switch
    {
        ExpertApplicationStatus.UnderReview => "Under review",
        ExpertApplicationStatus.NeedsInformation => "More information requested",
        _ => status.ToString()
    };

    public static string Event(ExpertApplicationEventType type) => type == ExpertApplicationEventType.NeedsInformation
        ? "More information requested" : type.ToString();
    public static string Date(DateTime date) => date.ToString("yyyy-MM-dd HH:mm 'UTC'", System.Globalization.CultureInfo.InvariantCulture);
    public static string FileSize(long bytes) => bytes < 1024 ? $"{bytes} B" :
        bytes < 1048576 ? $"{bytes / 1024d:0.0} KiB" : $"{bytes / 1048576d:0.00} MiB";

    public static string Document(ExpertDocumentSummary document) => document.DeletedAtUtc.HasValue ? "Deleted" :
        document.LocalOnly ? "Not scanned — Local development only" : document.Status switch
    {
        ExpertDocumentStatus.Clean when document.FileAvailable => "Retained · Scan passed",
        ExpertDocumentStatus.Pending => "Quarantined",
        ExpertDocumentStatus.Rejected => "Rejected by validation",
        _ => "Unavailable for download"
    };
}
