using Microsoft.Data.SqlClient;
using SkillsSwap.Data;
using SkillsSwap.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Logging.Abstractions;
using SkillsSwap.Services;

namespace SkillsSwap.Tests;

public sealed class SqlServerExpertFoundationFactAttribute : FactAttribute
{
    public SqlServerExpertFoundationFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("SKILLSWAP_PHASE07B_SQL") != "1")
            Skip = "Requires the isolated SkillsSwap_Phase07B_Integration database.";
    }
}

public sealed class SqlServerExpertFoundationTests
{
    private const string Connection = "Server=localhost;Database=SkillsSwap_Phase07B_Integration;Integrated Security=True;TrustServerCertificate=True";

    [SqlServerExpertFoundationFact]
    public async Task SQL_enforces_skill_revision_document_audit_and_rowversion_integrity()
    {
        await using var connection = await OpenAsync();
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync();
        await using var db = CreateContext(connection);
        await db.Database.UseTransactionAsync(transaction);
        await CheckIntegrityAsync(db);
        await transaction.RollbackAsync();
    }

    [SqlServerExpertFoundationFact]
    public async Task Competing_writers_cannot_replace_a_committed_review_with_a_stale_rowversion()
    {
        await using var firstConnection = await OpenAsync();
        await using var secondConnection = await OpenAsync();
        await using var first = CreateContext(firstConnection);
        await using var second = CreateContext(secondConnection);
        var original = await first.ExpertApplications.SingleAsync(a => a.Experience == "Legacy experience must survive");
        var stale = await second.ExpertApplications.SingleAsync(a => a.Id == original.Id);
        var previousStatus = original.Status;
        try
        {
            original.Status = ExpertApplicationStatus.Rejected;
            await first.SaveChangesAsync();
            stale.Status = ExpertApplicationStatus.NeedsInformation;
            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => second.SaveChangesAsync());
            Assert.Equal(ExpertApplicationStatus.Rejected,
                (await first.ExpertApplications.AsNoTracking().SingleAsync(a => a.Id == original.Id)).Status);
        }
        finally
        {
            original.Status = previousStatus;
            await first.SaveChangesAsync();
        }
    }

    [SqlServerExpertFoundationFact]
    public async Task Cleanup_removes_old_unreferenced_files_and_preserves_recent_files()
    {
        await using var connection = await OpenAsync();
        await using var db = CreateContext(connection);
        var root = Directory.CreateTempSubdirectory("skillswap-cleanup-test-").FullName;
        var storageKey = Guid.NewGuid().ToString("N").ToUpperInvariant() + Guid.NewGuid().ToString("N").ToUpperInvariant();
        var application = await db.ExpertApplications.SingleAsync(a => a.Experience == "Legacy experience must survive");
        var revision = new ExpertApplicationRevision
        {
            ExpertApplicationId = application.Id, RevisionNumber = 2147483647, SubmittedByUserId = application.UserId,
            Experience = "Isolated cleanup fixture", TeachingApproach = "Isolated cleanup fixture"
        };
        try
        {
            var storage = ExpertDocumentTests.CreateStorage(root);
            var old = Path.Combine(root, new string('C', 64) + ".pdf");
            var recent = Path.Combine(root, new string('D', 64) + ".pdf");
            var referenced = Path.Combine(root, storageKey + ".pdf");
            await File.WriteAllTextAsync(old, "isolated synthetic file");
            await File.WriteAllTextAsync(recent, "isolated synthetic file");
            await File.WriteAllTextAsync(referenced, "isolated synthetic file");
            File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-2));
            File.SetLastWriteTimeUtc(referenced, DateTime.UtcNow.AddDays(-2));
            db.Add(revision);
            await db.SaveChangesAsync();
            db.Add(new ExpertApplicationDocument
            {
                Id = Guid.NewGuid(), RevisionId = revision.Id, DisplayFileName = "synthetic.pdf", StorageKey = storageKey,
                SizeBytes = new FileInfo(referenced).Length
            });
            await db.SaveChangesAsync();
            var service = new ExpertDocumentService(db, storage, new ForbidAuthorization(), TimeProvider.System,
                NullLogger<ExpertDocumentService>.Instance);
            await service.CleanupAsync();
            await service.CleanupAsync();
            Assert.False(File.Exists(old));
            Assert.True(File.Exists(recent));
            Assert.True(File.Exists(referenced));
        }
        finally
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE dbo.ExpertApplicationDocuments WHERE StorageKey = {storageKey}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE dbo.ExpertApplicationRevisions WHERE Id = {revision.Id} AND Experience = 'Isolated cleanup fixture'");
            Directory.Delete(root, true);
        }
    }

    private static ApplicationDbContext CreateContext(SqlConnection connection) =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlServer(connection).Options);

    private static async Task<SqlConnection> OpenAsync()
    {
        var connection = new SqlConnection(Connection);
        try
        {
            await connection.OpenAsync();
            await using var guard = connection.CreateCommand();
            guard.CommandText = """
                IF DB_NAME() <> N'SkillsSwap_Phase07B_Integration'
                    OR CAST(SERVERPROPERTY('ServerName') AS nvarchar(128)) <> N'DESKTOP-70O9F5H'
                    THROW 51000, 'Expert integration database allowlist mismatch.', 1;
                """;
            await guard.ExecuteNonQueryAsync();
            return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    private static async Task CheckIntegrityAsync(ApplicationDbContext db)
    {
        var skills = await db.Skills.AsNoTracking().OrderBy(s => s.Id).Take(2).Select(s => s.Id).ToListAsync();
        var user = new ApplicationUser { Id = Guid.NewGuid(), FullName = "Isolated expertise fixture" };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        var application = new ExpertApplication { UserId = user.Id, SkillId = skills[0] };
        var another = new ExpertApplication { UserId = user.Id, SkillId = skills[1] };
        db.AddRange(application, another);
        await db.SaveChangesAsync();
        Assert.True(application.Id > 0);
        Assert.Equal(8, application.RowVersion.Length);
        var revision = new ExpertApplicationRevision
        {
            ExpertApplicationId = application.Id, RevisionNumber = 1, SubmittedByUserId = user.Id,
            Experience = "Isolated experience", TeachingApproach = "Isolated teaching"
        };
        db.Add(revision);
        await db.SaveChangesAsync();
        var oldVersion = application.RowVersion.ToArray();
        application.CurrentRevisionNumber = 1;
        db.Add(new ExpertApplicationDocument
        {
            Id = Guid.NewGuid(), RevisionId = revision.Id, DisplayFileName = "synthetic.pdf",
            StorageKey = new string('B', 64), SizeBytes = 5
        });
        db.Add(new ExpertApplicationEvent
        {
            ExpertApplicationId = application.Id, RevisionId = revision.Id, ActorUserId = user.Id,
            Type = ExpertApplicationEventType.Submitted, NewStatus = ExpertApplicationStatus.UnderReview
        });
        await db.SaveChangesAsync();
        Assert.False(oldVersion.SequenceEqual(application.RowVersion));
        Assert.Equal(0, await db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE dbo.ExpertApplications SET Status = 2 WHERE Id = {application.Id} AND RowVersion = {oldVersion}"));
        Assert.Equal("Isolated experience", (await db.ExpertApplicationRevisions.AsNoTracking().SingleAsync(x => x.Id == revision.Id)).Experience);

        await RejectAsync($"INSERT dbo.ExpertApplications (UserId, SkillId, Experience, TeachingApproach, Status, SubmittedAtUtc) VALUES ({user.Id}, {skills[0]}, '', '', 0, SYSUTCDATETIME())", 2601);
        await RejectAsync($"INSERT dbo.ExpertApplicationRevisions (ExpertApplicationId, RevisionNumber, Experience, TeachingApproach, SubmittedByUserId) VALUES ({application.Id}, 1, '', '', {user.Id})", 2627);
        await RejectAsync($"UPDATE dbo.ExpertApplications SET CurrentRevisionNumber = 1 WHERE Id = {another.Id}", 547);
        await RejectAsync($"DELETE dbo.ExpertApplicationRevisions WHERE Id = {revision.Id}", 547);
        await RejectAsync($"DELETE dbo.Skills WHERE Id = {skills[0]}", 547);
        async Task RejectAsync(FormattableString statement, int expected)
        {
            var failure = await Assert.ThrowsAsync<SqlException>(() => db.Database.ExecuteSqlInterpolatedAsync(statement));
            Assert.Equal(expected, failure.Number);
        }
    }

    private sealed class ForbidAuthorization : IAuthorizationService
    {
        public Task<AuthorizationResult> AuthorizeAsync(System.Security.Claims.ClaimsPrincipal user, object? resource,
            IEnumerable<IAuthorizationRequirement> requirements) => Task.FromResult(AuthorizationResult.Failed());
        public Task<AuthorizationResult> AuthorizeAsync(System.Security.Claims.ClaimsPrincipal user, object? resource,
            string policyName) => Task.FromResult(AuthorizationResult.Failed());
    }
}
