using System.Net;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using SkillsSwap.Models;

namespace SkillsSwap.Services;

public sealed class LocalExpertDocuments(IWebHostEnvironment environment, IConfiguration configuration,
    IServer server, IHttpContextAccessor requests) : IExpertUploadReadiness
{
    public const string KeyPrefix = "07DE70CA10000000";
    public bool IsAvailable => requests.HttpContext is { } request &&
        IsLoopbackHost(request.Request.Host.Host) &&
        !configuration.GetValue<bool>("FORWARDEDHEADERS_ENABLED") &&
        !string.Equals(Environment.GetEnvironmentVariable("ASPNETCORE_FORWARDEDHEADERS_ENABLED"), "true", StringComparison.OrdinalIgnoreCase) &&
        !request.Request.Headers.Keys.Any(name => name.Equals("Forwarded", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("X-Forwarded-", StringComparison.OrdinalIgnoreCase)) &&
        IsAllowed(environment.EnvironmentName,
        configuration.GetValue<bool>("ExpertDocuments:AllowTrustedLocalUpload"),
        server.Features.Get<IServerAddressesFeature>()?.Addresses ?? [],
        request.Connection.LocalIpAddress, request.Connection.RemoteIpAddress) &&
        !string.IsNullOrWhiteSpace(configuration["ExpertDocuments:StorageRoot"]);

    public static bool IsAllowed(string environment, bool optedIn, IEnumerable<string> bindings,
        IPAddress? local, IPAddress? remote)
    {
        var addresses = bindings.ToArray();
        return environment == Environments.Development && optedIn && IsLoopback(local) && IsLoopback(remote) &&
            addresses.Length > 0 && addresses.All(address =>
                Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" &&
                IsLoopbackHost(uri.Host));
    }

    private static bool IsLoopbackHost(string host) => host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
        IPAddress.TryParse(host.Trim('[', ']'), out var ip) && IsLoopback(ip);

    private static bool IsLoopback(IPAddress? ip) => ip is not null &&
        IPAddress.IsLoopback(ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip);

    public static bool CanReview(ExpertDocumentStatus status, string key, bool local)
    {
        var localDocument = key.StartsWith(KeyPrefix, StringComparison.Ordinal);
        return localDocument ? local && status == ExpertDocumentStatus.ScanUnavailable : status == ExpertDocumentStatus.Clean;
    }
}
