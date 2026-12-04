namespace SkillsSwap.Models;

public sealed record ChatConversation(long Id, string Skill, string Partner, string? ProfileImage,
    string? LastBody, DateTime? LastAt, int Unread, bool IsExpert = false, DateTimeOffset? SessionStartsAt = null);

public sealed record LearningChatPage(IReadOnlyList<ChatConversation> Conversations, long? SelectedId, bool CanSend, bool AllowPdf = false);

public sealed record ChatPdf(string Name, int Bytes, string DownloadUrl);

public sealed record ChatMessage(long Id, string Body, DateTime SentAt, bool Mine, bool Unread, ChatPdf? Pdf = null)
{
    public string Utc => DateTime.SpecifyKind(SentAt, DateTimeKind.Utc).ToString("O");
}
