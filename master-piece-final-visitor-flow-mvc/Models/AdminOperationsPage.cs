namespace SkillsSwap.Models;

public enum AdminOperationKind { Requests, PeerSessions, ExpertBookings }
public sealed record AdminOperationRow(long Id, string Learner, string Teacher, string SkillEn, string SkillAr,
    int Status, DateTimeOffset Date, int? Duration);
public sealed record AdminOperationsPage(AdminOperationKind Kind, string Search, int? Status, AdminPage Page,
    int Requests, int PeerSessions, int ExpertBookings, IReadOnlyList<AdminOperationRow> Rows);
