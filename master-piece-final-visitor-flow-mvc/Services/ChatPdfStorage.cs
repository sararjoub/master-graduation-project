using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SkillsSwap.Data;
using SkillsSwap.Models;

namespace SkillsSwap.Services;

public sealed class ChatPdfStorage(ApplicationDbContext db, IWebHostEnvironment environment,
    IConfiguration configuration, IServer server, DefenseDemoMode demo, TimeProvider clock, PeerSessionService locks, ILogger<ChatPdfStorage> logger)
{
    public const int MaxFileBytes = 5 * 1024 * 1024;
    public const int MaxRequestBytes = MaxFileBytes + 64 * 1024;
    public const int DailyBytes = 50 * 1024 * 1024;
    public const int RetentionDays = 90;
    internal static string FileLock(string key) => $"SkillSwap:ChatPdfFile:{key}";
    private static readonly SemaphoreSlim ValidationSlots = new(2, 2);

    private string Root
    {
        get
        {
            var sql = new SqlConnectionStringBuilder(db.Database.GetDbConnection().ConnectionString);
            var identity = $"{demo.Enabled}|{sql.DataSource.ToUpperInvariant()}|{sql.InitialCatalog.ToUpperInvariant()}";
            var suffix = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)))[..24];
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SkillSwap-ChatPdf-" + suffix);
        }
    }

    private ExpertDocumentStorage Files => new(Options.Create(new ExpertDocumentOptions { StorageRoot = Root }),
        environment, new UnavailableExpertMalwareScanner(), clock);

    public bool Allows(HttpContext context)
    {
        var host = context.Request.Host.Host;
        return (host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
                IPAddress.TryParse(host.Trim('[', ']'), out var address) && IPAddress.IsLoopback(address)) &&
            !configuration.GetValue<bool>("FORWARDEDHEADERS_ENABLED") &&
            !string.Equals(Environment.GetEnvironmentVariable("ASPNETCORE_FORWARDEDHEADERS_ENABLED"), "true", StringComparison.OrdinalIgnoreCase) &&
            !context.Request.Headers.Keys.Any(name => name.Equals("Forwarded", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("X-Forwarded-", StringComparison.OrdinalIgnoreCase)) &&
            LocalExpertDocuments.IsAllowed(environment.EnvironmentName, configuration.GetValue<bool>(
                demo.Enabled ? "ChatPdf:AllowDefenseDemoUpload" : "ChatPdf:AllowDevelopmentUpload"),
                server.Features.Get<IServerAddressesFeature>()?.Addresses ?? [],
                context.Connection.LocalIpAddress, context.Connection.RemoteIpAddress);
    }

    public async Task<ChatAttachment> StageAsync(IFormFile file, CancellationToken ct)
    {
        var name = ExpertDocumentStorage.SanitizeName(file.FileName);
        if (file.Length is <= 0 or > MaxFileBytes || !Path.GetExtension(name).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Choose one PDF no larger than 5 MiB.");

        var key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var root = Root;
        var path = Files.Resolve(key, provisionLocalRoot: true, localRootOverride: root);
        var created = false;
        try
        {
            await using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                await using var input = file.OpenReadStream();
                var buffer = new byte[64 * 1024];
                int read;
                while ((read = await input.ReadAsync(buffer, ct)) != 0)
                {
                    if (output.Length + read > MaxFileBytes) throw new InvalidDataException("Choose one PDF no larger than 5 MiB.");
                    await output.WriteAsync(buffer.AsMemory(0, read), ct);
                }
                if (output.Length != file.Length) throw new InvalidDataException("The PDF upload is incomplete.");
            }
            ExpertDocumentStorage.RestrictFileExecution(path);
            await ValidationSlots.WaitAsync(ct);
            try { ExpertDocumentStorage.ValidatePdf(path, trustedLocal: false); }
            finally { ValidationSlots.Release(); }
            return new ChatAttachment { StorageKey = key, FileName = name, SizeBytes = (int)file.Length,
                UploadedAtUtc = clock.GetUtcNow().UtcDateTime };
        }
        catch
        {
            if (created) TryDelete(key);
            throw;
        }
    }

    public Stream? Open(ChatAttachment attachment)
    {
        try
        {
            var file = new FileStream(Files.Resolve(attachment.StorageKey), FileMode.Open, FileAccess.Read, FileShare.Read);
            if (file.Length == attachment.SizeBytes) return file;
            file.Dispose();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { }
        return null;
    }

    public bool TryDelete(string key)
    {
        try
        {
            File.Delete(Files.Resolve(key));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            logger.LogWarning("Chat PDF cleanup will retry ({ErrorType}).", ex.GetType().Name);
            return false;
        }
    }

    public async Task CleanupAsync(CancellationToken ct)
    {
        if (!environment.IsDevelopment() || !Directory.Exists(Root)) return;
        var now = clock.GetUtcNow().UtcDateTime;
        var cutoff = now.AddDays(-RetentionDays);
        var expired = await db.Set<ChatAttachment>().Where(a => a.UploadedAtUtc <= cutoff)
            .OrderBy(a => a.UploadedAtUtc).ThenBy(a => a.MessageId).Select(a => new { a.MessageId, a.StorageKey })
            .Take(200).ToListAsync(ct);
        foreach (var attachment in expired)
        {
            ct.ThrowIfCancellationRequested();
            if (TryDelete(attachment.StorageKey))
                await db.Set<ChatAttachment>().Where(a => a.MessageId == attachment.MessageId && a.UploadedAtUtc <= cutoff)
                    .ExecuteDeleteAsync(ct);
        }

        foreach (var path in Directory.EnumerateFiles(Files.Root(), "*.pdf"))
        {
            ct.ThrowIfCancellationRequested();
            var key = Path.GetFileNameWithoutExtension(path);
            if (key.Length != 64 || !key.All(Uri.IsHexDigit) || key != key.ToUpperInvariant() ||
                File.GetLastWriteTimeUtc(path) > now.AddDays(-1)) continue;
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            if (!await locks.LockAsync(FileLock(key), ct)) continue;
            if (!await db.Set<ChatAttachment>().AnyAsync(a => a.StorageKey == key, ct))
                TryDelete(key);
            await transaction.CommitAsync(ct);
        }
    }
}
