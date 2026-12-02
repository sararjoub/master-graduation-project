using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Options;
using PdfSharp.Pdf;
using SkillsSwap.Models;
using SkillsSwap.Services;

namespace SkillsSwap.Tests;

public sealed class ExpertDocumentTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("skillswap-expert-test-").FullName;

    [Fact]
    public async Task Standard_web_links_are_allowed_only_for_trusted_local_uploads()
    {
        using var document = new PdfDocument();
        document.AddPage().AddWebLink(new PdfRectangle(new PdfSharp.Drawing.XRect(10, 10, 50, 20)), "https://example.com/portfolio");
        using var buffer = new MemoryStream();
        document.Save(buffer, false);
        var pdf = buffer.ToArray();

        await Assert.ThrowsAsync<InvalidDataException>(() => Storage().StageAsync(Pair(pdf)));
        var staged = await Storage().StageAsync(Pair(pdf), trustedLocal: true);
        Assert.Equal(2, staged.Count);
        Assert.All(staged, file => Assert.Equal(ExpertDocumentStatus.ScanUnavailable, file.Status));
    }

    [Fact]
    public async Task Trusted_local_upload_accepts_associated_file_metadata_but_rejects_active_actions()
    {
        var storage = Storage();
        await Assert.ThrowsAsync<InvalidDataException>(() => storage.StageAsync(Pair(Pdf(encrypted: true)), trustedLocal: true));
        Assert.Empty(Directory.EnumerateFiles(root));
        await Assert.ThrowsAsync<InvalidDataException>(() => storage.StageAsync(Pair(Pdf(active: true)), trustedLocal: true));
        await Assert.ThrowsAsync<InvalidDataException>(() => storage.StageAsync(Pair(Pdf(associated: true))));
        var staged = await storage.StageAsync(Pair(Pdf(associated: true)), trustedLocal: true);
        Assert.Equal(2, staged.Count);
        Assert.All(staged, file => Assert.Equal(ExpertDocumentStatus.ScanUnavailable, file.Status));
    }

    [Fact]
    public async Task Multipart_files_with_a_shared_buffer_are_opened_and_read_one_at_a_time()
    {
        var pdf = Pdf();
        using var body = new MemoryStream([.. pdf, .. pdf]);
        var cv = new FormFile(body, 0, pdf.Length, "cv", "cv.pdf");
        var evidence = new FormFile(body, pdf.Length, pdf.Length, "evidence", "certificate.pdf");
        using (var first = cv.OpenReadStream())
        using (evidence.OpenReadStream())
        {
            Assert.Throws<InvalidOperationException>(() => first.ReadByte());
        }

        var staged = await Storage().StageAsync([
            new(ExpertDocumentType.Cv, cv.FileName, "application/pdf", cv.OpenReadStream),
            new(ExpertDocumentType.Qualification, evidence.FileName, "application/octet-stream", evidence.OpenReadStream)]);
        Assert.Equal(2, staged.Count);
        Assert.All(staged, document => Assert.Equal(pdf.Length, document.SizeBytes));
    }

    [Fact]
    public async Task Valid_pdfs_get_new_keys_and_remain_unavailable_without_a_scan()
    {
        var files = await Storage().StageAsync(Pair(Pdf()));
        Assert.All(files, file =>
        {
            Assert.Equal(ExpertDocumentStatus.ScanUnavailable, file.Status);
            Assert.Matches("^[A-F0-9]{64}$", file.StorageKey);
            Assert.True(File.Exists(Path.Combine(root, file.StorageKey + ".pdf")));
        });
        Assert.NotEqual(files[0].StorageKey, files[1].StorageKey);
        Assert.NotEqual(files[0].Id, files[1].Id);
    }

    [Fact]
    public async Task A_confirmed_scan_marks_the_staged_document_clean()
    {
        var files = await Storage(scanner: new CleanScanner()).StageAsync(Pair(Pdf()));
        Assert.All(files, file => Assert.Equal(ExpertDocumentStatus.Clean, file.Status));
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("extension")]
    [InlineData("mime")]
    [InlineData("not-pdf")]
    [InlineData("malformed")]
    [InlineData("encrypted")]
    [InlineData("active")]
    [InlineData("oversized")]
    [InlineData("aggregate")]
    [InlineData("missing-cv")]
    [InlineData("too-many")]
    public async Task Invalid_batches_leave_no_staged_files(string error)
    {
        var pdf = Pdf();
        var valid = Pair(pdf);
        ExpertDocumentUpload[] files = error switch
        {
            "empty" => [valid[0], Upload(ExpertDocumentType.Qualification, [])],
            "extension" => [valid[0], Upload(ExpertDocumentType.Qualification, pdf, "award.zip")],
            "mime" => [valid[0], Upload(ExpertDocumentType.Qualification, pdf, type: "text/plain")],
            "not-pdf" => Pair("plain text"u8.ToArray()),
            "malformed" => Pair("%PDF-1.7\ninvalid\n%%EOF"u8.ToArray()),
            "encrypted" => Pair(Pdf(encrypted: true)),
            "active" => Pair(Pdf(active: true)),
            "oversized" => Pair(new byte[ExpertDocumentOptions.MaxDocumentBytes + 1]),
            "missing-cv" => [valid[1]],
            "too-many" => [.. valid, .. Pair(pdf), Upload(ExpertDocumentType.Qualification, pdf)],
            _ => valid
        };
        await Assert.ThrowsAsync<InvalidDataException>(() => Storage(
            batchBytes: error == "aggregate" ? pdf.Length + 1 : ExpertDocumentOptions.MaxBatchBytes).StageAsync(files));
        Assert.Empty(Directory.EnumerateFiles(root));
    }

    [Fact]
    public async Task Public_or_repository_storage_is_rejected()
    {
        var service = Storage(environment: new TestEnvironment { ContentRootPath = root, WebRootPath = root });
        await Assert.ThrowsAnyAsync<IOException>(() => service.StageAsync(Pair(Pdf())));
        Assert.Empty(Directory.EnumerateFiles(root));
    }

    [Fact]
    public void Resource_access_requires_clean_file_and_eligible_owner_or_reviewer()
    {
        var owner = Guid.NewGuid();
        var other = Guid.NewGuid();
        var clean = new ExpertApplicationDocument { StorageKey = "key", DisplayFileName = "cv.pdf", Status = ExpertDocumentStatus.Clean };
        var staged = new ExpertApplicationDocument { StorageKey = "key", DisplayFileName = "cv.pdf", Status = ExpertDocumentStatus.ScanUnavailable };
        Assert.True(ExpertDocumentService.CanAccess(clean, owner, owner, false, true));
        Assert.True(ExpertDocumentService.CanAccess(clean, owner, other, true, false));
        Assert.False(ExpertDocumentService.CanAccess(clean, owner, other, false, true));
        Assert.False(ExpertDocumentService.CanAccess(clean, owner, owner, false, false));
        Assert.False(ExpertDocumentService.CanAccess(staged, owner, owner, true, true));
        clean.DeletedAtUtc = DateTime.UtcNow;
        Assert.False(ExpertDocumentService.CanAccess(clean, owner, owner, true, true));
    }

    [Fact]
    public void Lifecycle_preserves_existing_values_and_sets_terminal_retention()
    {
        Assert.Equal(Enumerable.Range(0, 6), Enum.GetValues<ExpertApplicationStatus>().Select(x => (int)x));
        var date = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        Assert.Null(ExpertDocumentService.RetentionDeadline(ExpertApplicationStatus.Approved, date));
        Assert.Equal(date.AddDays(90), ExpertDocumentService.RetentionDeadline(ExpertApplicationStatus.Revoked, date));
        Assert.Equal(date.AddDays(90), ExpertDocumentService.RetentionDeadline(ExpertApplicationStatus.Withdrawn, date));
        Assert.Equal(date.AddDays(90), ExpertDocumentService.RetentionDeadline(ExpertApplicationStatus.Rejected, date));
        Assert.True(ExpertApplicationRules.CanTransition(ExpertApplicationStatus.Approved, ExpertApplicationEventType.Revoked, "Qualification invalid"));
        Assert.False(ExpertApplicationRules.CanTransition(ExpertApplicationStatus.Approved, ExpertApplicationEventType.Rejected, "Qualification invalid"));
        Assert.True(ExpertApplicationRules.CanTransition(ExpertApplicationStatus.Revoked, ExpertApplicationEventType.Resubmitted, null));
        Assert.False(ExpertApplicationRules.ValidSubmission(" ", "Teaching", null, null));
        Assert.False(ExpertApplicationRules.ValidSubmission("Experience", "Teaching", "file:///C:/file.pdf", null));
    }

    [Fact]
    public void Browser_paths_and_unsafe_display_characters_are_removed() =>
        Assert.Equal("cert.pdf", ExpertDocumentStorage.SanitizeName(@"C:\fakepath\..\ce<rt.pdf"));

    private ExpertDocumentStorage Storage(int batchBytes = ExpertDocumentOptions.MaxBatchBytes,
        IExpertMalwareScanner? scanner = null, IWebHostEnvironment? environment = null) =>
        CreateStorage(root, batchBytes, scanner, environment);

    internal static ExpertDocumentStorage CreateStorage(string root, int batchBytes = ExpertDocumentOptions.MaxBatchBytes,
        IExpertMalwareScanner? scanner = null, IWebHostEnvironment? environment = null)
    {
        if (OperatingSystem.IsWindows())
        {
            var directory = new DirectoryInfo(root);
            var acl = System.IO.FileSystemAclExtensions.GetAccessControl(directory);
            using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
            acl.SetAccessRuleProtection(true, false);
            acl.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(identity.User!,
                System.Security.AccessControl.FileSystemRights.FullControl,
                System.Security.AccessControl.InheritanceFlags.ContainerInherit | System.Security.AccessControl.InheritanceFlags.ObjectInherit,
                System.Security.AccessControl.PropagationFlags.None, System.Security.AccessControl.AccessControlType.Allow));
            System.IO.FileSystemAclExtensions.SetAccessControl(directory, acl);
        }
        return new ExpertDocumentStorage(Options.Create(new ExpertDocumentOptions { StorageRoot = root, BatchBytes = batchBytes }),
            environment ?? new TestEnvironment(), scanner ?? new UnavailableExpertMalwareScanner(), TimeProvider.System);
    }

    private static ExpertDocumentUpload[] Pair(byte[] data) =>
        [Upload(ExpertDocumentType.Cv, data), Upload(ExpertDocumentType.Qualification, data)];

    private static ExpertDocumentUpload Upload(ExpertDocumentType kind, byte[] data, string name = "document.pdf",
        string type = "application/pdf") => new(kind, name, type, new MemoryStream(data));

    private static byte[] Pdf(bool encrypted = false, bool active = false, bool associated = false)
    {
        using var pdf = new PdfDocument();
        var page = pdf.AddPage();
        if (encrypted) pdf.SecuritySettings.UserPassword = "Test only";
        if (active) page.Elements.SetString("/AA", "blocked");
        if (associated) page.Elements.SetName("/AF", "/EmbeddedFile");
        using var stream = new MemoryStream();
        pdf.Save(stream, false);
        return stream.ToArray();
    }

    public void Dispose() => Directory.Delete(root, true);

    private sealed class CleanScanner : IExpertMalwareScanner
    {
        public Task<ExpertDocumentStatus> ScanAsync(string privatePath, CancellationToken cancellationToken) =>
            Task.FromResult(ExpertDocumentStatus.Clean);
    }

    private sealed class TestEnvironment : IWebHostEnvironment
    {
        public string ApplicationName { get; set; } = "";
        public string EnvironmentName { get; set; } = "Testing";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public string WebRootPath { get; set; } = Path.Combine(AppContext.BaseDirectory, "wwwroot");
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
    }
}
