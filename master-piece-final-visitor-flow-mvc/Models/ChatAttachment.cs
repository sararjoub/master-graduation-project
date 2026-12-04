namespace SkillsSwap.Models;

public sealed class ChatAttachment
{
    public long MessageId { get; set; }
    public Message Message { get; set; } = null!;
    public string StorageKey { get; set; } = "";
    public string FileName { get; set; } = "";
    public int SizeBytes { get; set; }
    public DateTime UploadedAtUtc { get; set; }
}
