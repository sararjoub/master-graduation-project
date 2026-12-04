using Microsoft.Extensions.Hosting;
using System.Security.Cryptography;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Runtime.Versioning;
using Microsoft.Extensions.Options;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Advanced;
using PdfSharp.Pdf.IO;
using SkillsSwap.Models;

namespace SkillsSwap.Services;

public sealed class ExpertDocumentOptions
{
    public const int MaxDocumentBytes = 5 * 1024 * 1024;
    public const int MaxBatchBytes = 20 * 1024 * 1024;
    public const int MaxMultipartBytes = 21 * 1024 * 1024;
    public string? StorageRoot { get; set; }
    public int DocumentBytes { get; set; } = MaxDocumentBytes;
    public int BatchBytes { get; set; } = MaxBatchBytes;
}

public interface IExpertMalwareScanner
{
    Task<ExpertDocumentStatus> ScanAsync(string privatePath, CancellationToken cancellationToken);
}

public sealed class UnavailableExpertMalwareScanner : IExpertMalwareScanner
{
    public Task<ExpertDocumentStatus> ScanAsync(string privatePath, CancellationToken cancellationToken) =>
        Task.FromResult(ExpertDocumentStatus.ScanUnavailable);
}

public sealed record ExpertDocumentUpload(ExpertDocumentType Type, string FileName, string ContentType, Func<Stream> OpenReadStream)
{
    public ExpertDocumentUpload(ExpertDocumentType type, string fileName, string contentType, Stream content)
        : this(type, fileName, contentType, () => content) { }
}

internal sealed class ExpertStorageException(string code, Exception? inner = null)
    : IOException("Private document storage is unavailable.", inner)
{
    public string Code { get; } = code;
}

public sealed class ExpertDocumentStorage(
    IOptions<ExpertDocumentOptions> options, IWebHostEnvironment environment,
    IExpertMalwareScanner scanner, TimeProvider clock)
{
    private const string PdfType = "application/pdf";
    private readonly SemaphoreSlim validationSlots = new(2, 2);
    private static readonly HashSet<string> ProhibitedNames = new(StringComparer.Ordinal)
    {
        "/A", "/AA", "/OpenAction", "/JS", "/JavaScript", "/Launch", "/RichMedia", "/EmbeddedFiles",
        "/EmbeddedFile", "/EF", "/AF", "/FileAttachment", "/AcroForm", "/XFA", "/GoToR",
        "/SubmitForm", "/ImportData", "/Encrypt", "/3D", "/Movie", "/Sound", "/Rendition"
    };

    public async Task<IReadOnlyList<ExpertApplicationDocument>> StageAsync(
        IReadOnlyList<ExpertDocumentUpload> uploads, CancellationToken ct = default, bool trustedLocal = false)
    {
        if (uploads.Count is < 2 or > 4 || uploads.Count(x => x.Type == ExpertDocumentType.Cv) != 1 ||
            uploads.Any(x => x.Type is not (ExpertDocumentType.Cv or ExpertDocumentType.Qualification)))
            throw new InvalidDataException("Upload one CV and one to three qualification documents.");

        var documents = new List<ExpertApplicationDocument>();
        var stagedPaths = new List<string>();
        long total = 0;
        var step = "PATH";
        try
        {
            foreach (var upload in uploads)
            {
                var name = SanitizeName(upload.FileName);
                if (!name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) ||
                    !IsPdfContentType(upload.ContentType))
                    throw new InvalidDataException("Only PDF documents are accepted.");

                var key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
                if (trustedLocal) key = LocalExpertDocuments.KeyPrefix + key[LocalExpertDocuments.KeyPrefix.Length..];
                else if (key.StartsWith(LocalExpertDocuments.KeyPrefix, StringComparison.Ordinal))
                    key = "F" + key[1..];
                step = "PATH";
                var path = Resolve(key, provisionLocalRoot: trustedLocal);
                step = "CREATE";
                long length;
                await using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stagedPaths.Add(path);
                    var buffer = new byte[64 * 1024];
                    length = 0;
                    int read;
                    step = "UPLOAD";
                    await using (var input = upload.OpenReadStream())
                    {
                        while (true)
                        {
                            step = "UPLOAD";
                            read = await input.ReadAsync(buffer, ct);
                            if (read == 0) break;
                            length += read;
                            total += read;
                            if (length > options.Value.DocumentBytes || total > options.Value.BatchBytes)
                                throw new InvalidDataException("The document upload exceeds the allowed size.");
                            step = "WRITE";
                            await output.WriteAsync(buffer.AsMemory(0, read), ct);
                        }
                    }
                    step = "WRITE";
                }

                step = "FILEACL";
                RestrictFileExecution(path);
                step = "PDF";
                await validationSlots.WaitAsync(ct);
                try { ValidatePdf(path, trustedLocal); }
                finally { validationSlots.Release(); }
                ExpertDocumentStatus status;
                using var scanTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                scanTimeout.CancelAfter(TimeSpan.FromSeconds(30));
                try
                {
                    var result = await scanner.ScanAsync(path, scanTimeout.Token).WaitAsync(scanTimeout.Token);
                    status = result is ExpertDocumentStatus.Clean or ExpertDocumentStatus.Rejected
                        ? result : ExpertDocumentStatus.ScanUnavailable;
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    status = ExpertDocumentStatus.ScanUnavailable;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    status = ExpertDocumentStatus.ScanUnavailable;
                }
                ct.ThrowIfCancellationRequested();
                documents.Add(new ExpertApplicationDocument
                {
                    Id = Guid.NewGuid(), Type = upload.Type, DisplayFileName = name, StorageKey = key,
                    SizeBytes = length, Status = status, CreatedAtUtc = clock.GetUtcNow().UtcDateTime
                });
            }
            return documents;
        }
        catch (Exception ex)
        {
            foreach (var path in stagedPaths)
            {
                try { File.Delete(path); }
                catch (IOException) { } // Unreferenced files remain eligible for the cleanup pass.
                catch (UnauthorizedAccessException) { }
            }
            if (ex is InvalidDataException or OperationCanceledException or ExpertStorageException) throw;
            throw new ExpertStorageException(step, ex);
        }
    }

    private static bool IsPdfContentType(string contentType) =>
        string.IsNullOrEmpty(contentType) || string.Equals(contentType, PdfType, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(contentType, "application/octet-stream", StringComparison.OrdinalIgnoreCase);

    internal static void ValidatePdf(string path, bool trustedLocal)
    {
        using var input = File.OpenRead(path);
        Span<byte> header = stackalloc byte[5];
        if (input.Read(header) != header.Length || !header.SequenceEqual("%PDF-"u8))
            throw new InvalidDataException("The PDF signature is invalid.");
        input.Position = Math.Max(0, input.Length - 1024);
        using var end = new MemoryStream();
        input.CopyTo(end);
        if (!System.Text.Encoding.ASCII.GetString(end.ToArray()).TrimEnd().EndsWith("%%EOF", StringComparison.Ordinal))
            throw new InvalidDataException("The PDF is incomplete.");
        input.Position = 0;

        try
        {
            using var pdf = PdfReader.Open(input, PdfDocumentOpenMode.Import);
            if (pdf.SecuritySettings.IsEncrypted ||
                pdf.PageCount is < 1 or > 200)
                throw new InvalidDataException("The PDF is encrypted or exceeds the supported page count.");

            var pending = new Stack<PdfItem>();
            foreach (var item in pdf.Internals.GetAllObjects()) pending.Push(item);
            var visited = new HashSet<PdfItem>(ReferenceEqualityComparer.Instance);
            while (pending.TryPop(out var item))
            {
                if (!visited.Add(item)) continue;
                if (visited.Count > 50000) throw new InvalidDataException("The PDF is too complex.");
                switch (item)
                {
                    case PdfReference reference when reference.Value is not null:
                        pending.Push(reference.Value);
                        break;
                    case PdfDictionary dictionary:
                        foreach (var key in dictionary.Elements.Keys)
                        {
                            if (IsBlockedPdfName(key, trustedLocal) && !(trustedLocal && IsStandardLocalPdfLink(dictionary, key)))
                                throw new InvalidDataException("The PDF contains active content.");
                            if (dictionary.Elements[key] is { } value) pending.Push(value);
                        }
                        break;
                    case PdfArray array:
                        foreach (PdfItem value in array.Elements) pending.Push(value);
                        break;
                    case PdfName name when IsBlockedPdfName(name.Value, trustedLocal):
                        throw new InvalidDataException("The PDF contains active content.");
                }
            }
        }
        catch (Exception ex) when (ex is not InvalidDataException and not OutOfMemoryException)
        {
            throw new InvalidDataException("The PDF cannot be read or is unsupported.");
        }
    }

    private static bool IsBlockedPdfName(string name, bool trustedLocal)
    {
        // PDF/A-3 and hybrid PDF exports may carry their source document as an associated file.
        return ProhibitedNames.Contains(name) &&
            !(trustedLocal && name is ("/AF" or "/EF" or "/EmbeddedFile" or "/EmbeddedFiles"));
    }

    private static bool IsStandardLocalPdfLink(PdfDictionary dictionary, string key)
    {
        if (key is not ("/A" or "/OpenAction")) return false;
        if (key == "/A" && dictionary.Elements.GetName("/Type") == "/StructElem") return true;

        var value = dictionary.Elements[key];
        if (value is PdfReference reference) value = reference.Value;
        if (key == "/OpenAction" && value is PdfArray) return true;
        if (value is not PdfDictionary action || action.Elements.ContainsKey("/Next")) return false;

        var actionType = action.Elements.GetName("/S");
        if (actionType == "/GoTo") return true;
        return key == "/A" && actionType == "/URI" &&
            dictionary.Elements.GetName("/Subtype") == "/Link" &&
            Uri.TryCreate(action.Elements.GetString("/URI"), UriKind.Absolute, out var target) &&
            target.Scheme is "http" or "https" && target.Host.Length > 0;
    }

    public static string SanitizeName(string untrustedName)
    {
        var leaf = untrustedName.Replace('\\', '/').Split('/')[^1];
        var name = new string(leaf.Where(c => !char.IsControl(c) && "<>:\"|?*".IndexOf(c) < 0 &&
            char.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.Format).ToArray()).Trim(' ', '.');
        return name.Length <= 180 ? name : name[..176] + name[^4..];
    }

    internal string Root() => Root(provisionLocalRoot: false);

    private string Root(bool provisionLocalRoot, string? localRootOverride = null)
    {
        if (options.Value.StorageRoot is not { } configured || !Path.IsPathFullyQualified(configured))
            throw new ExpertStorageException("CONFIG");
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(configured));
        var content = Path.TrimEndingDirectorySeparator(Path.GetFullPath(environment.ContentRootPath));
        var repository = content;
        for (var directory = new DirectoryInfo(content); directory is not null; directory = directory.Parent)
            if (Directory.Exists(Path.Combine(directory.FullName, ".git")) || File.Exists(Path.Combine(directory.FullName, ".git")))
            {
                repository = directory.FullName;
                break;
            }
        if (Overlaps(root, repository) || environment.WebRootPath is { } webRoot && Overlaps(root, webRoot))
            throw new ExpertStorageException("OVERLAP");
        var rootDirectory = new DirectoryInfo(root);
        var expectedLocalRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SkillSwap-Development", "ExpertDocuments");
        var isDefaultLocalRoot = string.Equals(root, localRootOverride ?? expectedLocalRoot, StringComparison.OrdinalIgnoreCase);
        var location = isDefaultLocalRoot ? "LOCAL" : "CUSTOM";
        var directories = new Stack<DirectoryInfo>();
        for (var directory = rootDirectory; directory is not null; directory = directory.Parent)
            directories.Push(directory);

        while (directories.TryPop(out var directory))
        {
            var depth = directories.Count;
            try { CheckDirectory(directory, location, depth); }
            catch (ExpertStorageException ex) when (OperatingSystem.IsWindows() && environment.IsDevelopment() &&
                provisionLocalRoot && isDefaultLocalRoot && depth <= 1 &&
                ex.InnerException is FileNotFoundException or DirectoryNotFoundException)
            {
                CreatePrivateWindowsDirectory(directory);
                CheckDirectory(directory, location, depth);
            }
        }

        if (!OperatingSystem.IsWindows() &&
            (File.GetUnixFileMode(root) & (UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute |
                UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute)) != 0)
            throw new ExpertStorageException("ROOTACL");
        if (OperatingSystem.IsWindows()) VerifyWindowsPermissions(root);
        return root;
    }

    private static void CheckDirectory(DirectoryInfo directory, string location, int depth)
    {
        FileAttributes attributes;
        try { attributes = File.GetAttributes(directory.FullName); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ExpertStorageException($"DIR-{location}-{depth}-{ex.HResult:X8}", ex);
        }
        if (!attributes.HasFlag(FileAttributes.Directory)) throw new ExpertStorageException("NOTDIR");
        if (attributes.HasFlag(FileAttributes.ReparsePoint)) throw new ExpertStorageException("REPARSE");
    }

    [SupportedOSPlatform("windows")]
    private static void CreatePrivateWindowsDirectory(DirectoryInfo directory)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new FileSystemAccessRule(identity.User!, FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        try { directory.Create(security); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ExpertStorageException($"PROVISION-{ex.HResult:X8}", ex);
        }
    }

    [SupportedOSPlatform("windows")]
    private static void VerifyWindowsPermissions(string root)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var allowed = new HashSet<string>(StringComparer.Ordinal)
        {
            identity.User!.Value, "S-1-5-18", "S-1-5-32-544"
        };
        var rules = new DirectoryInfo(root).GetAccessControl().GetAccessRules(true, true, typeof(SecurityIdentifier));
        if (rules.OfType<FileSystemAccessRule>().Any(rule => rule.AccessControlType == AccessControlType.Allow &&
                !allowed.Contains(rule.IdentityReference.Value)))
            throw new ExpertStorageException("ROOTACL");
    }

    internal static void RestrictFileExecution(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            var file = new FileInfo(path);
            var policy = file.GetAccessControl();
            policy.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.WorldSid, null),
                FileSystemRights.ExecuteFile, AccessControlType.Deny));
            file.SetAccessControl(policy);
        }
        else
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    private static bool Overlaps(string left, string right) =>
        Within(left, right) || Within(right, left);

    private static bool Within(string path, string directory)
    {
        var relative = Path.GetRelativePath(directory, path);
        return !Path.IsPathRooted(relative) && relative != ".." &&
            !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    internal string Resolve(string key, bool provisionLocalRoot = false, string? localRootOverride = null)
    {
        if (key.Length != 64 || !key.All(Uri.IsHexDigit) || key != key.ToUpperInvariant())
            throw new InvalidDataException("Invalid document identifier.");
        var path = Path.Combine(Root(provisionLocalRoot, localRootOverride), key + ".pdf");
        try
        {
            if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                throw new ExpertStorageException("FILEREPARSE");
        }
        catch (FileNotFoundException) { }
        return path;
    }

    internal void Discard(IEnumerable<ExpertApplicationDocument> staged)
    {
        foreach (var document in staged)
        {
            try { File.Delete(Resolve(document.StorageKey)); }
            catch (IOException) { } // SQL-aware orphan cleanup can retry later.
            catch (UnauthorizedAccessException) { }
        }
    }

    internal bool IsAvailable(string key, long size)
    {
        try { return new FileInfo(Resolve(key)).Length == size; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { return false; }
    }
}
