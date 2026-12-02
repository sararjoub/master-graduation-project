using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using System.Text.Json;

namespace SkillsSwap.Models;

public sealed class MemberSkillChange
{
    [Range(1, int.MaxValue)] public int SkillId { get; set; }
    public SkillIntent Intent { get; set; }
    public SkillLevel Level { get; set; }
    [StringLength(1000)] public string? Experience { get; set; }
    [StringLength(64)] public string? Version { get; set; }
    public string? Operation { get; set; }
}

public sealed record MemberSkillRow(int Id, string Name, string Category, string SubCategory,
    SkillIntent Intent, SkillLevel Level, string? Experience, DateTime AddedAtUtc)
{
    public string Version => GetVersion(Level, Experience, AddedAtUtc);
    public static string GetVersion(SkillLevel level, string? experience, DateTime added) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { level, experience, ticks = added.Ticks })));
}
public sealed record MemberSkillOption(int Id, string Name, int CategoryId, string Category, int SubCategoryId, string SubCategory);
public sealed record ManageSkillsPage(List<MemberSkillRow> Rows, List<MemberSkillOption> Catalogue);
