using System.Net;

namespace SkillsSwap.Services;

public sealed class PayPalSandboxOptions
{
    public const string Origin = "https://localhost:7186";
    public const string ProviderName = "PayPal Sandbox";
    public static readonly Uri Api = new("https://api-m.sandbox.paypal.com/");

    public bool Enabled { get; set; }
    public string ClientId { get; set; } = "";
    public string ClientSecret { get; set; } = "";
    public string MerchantId { get; set; } = "";

    public bool IsAvailable(HttpRequest request) =>
        Enabled && !string.IsNullOrWhiteSpace(ClientId) && !string.IsNullOrWhiteSpace(ClientSecret) &&
        PayPalSandboxClient.IsProviderId(MerchantId) && request.IsHttps &&
        request.Host.Equals(new HostString("localhost", 7186)) &&
        request.HttpContext.Connection.RemoteIpAddress is { } address &&
        IPAddress.IsLoopback(address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address);
}

