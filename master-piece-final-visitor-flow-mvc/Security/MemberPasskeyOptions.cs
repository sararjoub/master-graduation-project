namespace SkillsSwap.Security;

public sealed class MemberPasskeyOptions
{
    public const string Origin = "https://localhost:7186";
    public bool Enabled { get; set; }

    public bool IsAvailable(HttpRequest request) =>
        Enabled && request.IsHttps && request.Host.Equals(new HostString("localhost", 7186));
}
