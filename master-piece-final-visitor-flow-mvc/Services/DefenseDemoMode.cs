using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using SkillsSwap.Data;

namespace SkillsSwap.Services;

public sealed class DefenseDemoMode
{
    public const string DatabaseName = "SkillsSwap_DefenseDemo";
    public const string DatabaseConnection = "Server=localhost;Database=" + DatabaseName +
        ";Integrated Security=True;TrustServerCertificate=True";
    public const string BookingPolicy = "expert-defense-demo-v1";
    internal const string EarlyCompletionNote = "Defense demonstration ended early. This is not a completed 40-minute session.";

    private DefenseDemoMode(bool enabled) => Enabled = enabled;

    public bool Enabled { get; }

    public static DefenseDemoMode FromConfiguration(bool requested, bool development)
    {
        if (requested && !development)
            throw new InvalidOperationException("Defense demonstration mode is only allowed in Development.");
        return new(requested);
    }

    internal bool Allows(ApplicationDbContext db)
    {
        if (!Enabled || !db.Database.IsSqlServer()) return false;
        var connection = new SqlConnectionStringBuilder(db.Database.GetDbConnection().ConnectionString);
        return string.Equals(connection.InitialCatalog, DatabaseName, StringComparison.Ordinal) &&
            string.Equals(connection.DataSource, "localhost", StringComparison.OrdinalIgnoreCase) &&
            connection.IntegratedSecurity && string.IsNullOrEmpty(connection.AttachDBFilename);
    }
}
