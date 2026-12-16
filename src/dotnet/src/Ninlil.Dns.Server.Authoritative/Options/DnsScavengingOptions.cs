// Define our namespace.
namespace Ninlil.Dns.Server.Authoritative.Options;

/// <summary>Configures the scheduled sweep of primary zones that opt into record aging.</summary>
public sealed class DnsScavengingOptions
{
    /// <summary>The application configuration section for scheduled record scavenging.</summary>
    public const string SectionName = "DnsServer:Scavenging";

    /// <summary>Runs scheduled sweeps. An administrator can still request an individual pass.</summary>
    public bool Enable { get; set; } = true;

    /// <summary>The delay before the first sweep and between completed sweeps.</summary>
    public TimeSpan Interval { get; set; } = TimeSpan.FromHours(1);
}
