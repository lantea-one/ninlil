using System.Net;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;

// Define our namespace.
namespace Ninlil.Dns.Server.Core.Hygiene;

/// <summary>Looks up a single-label name locally before either resolver contacts an upstream.</summary>
public interface ILocalHostNameSource
{
    /// <summary>Lower values take precedence. See <see cref="LocalHostNameSourceOrder"/>.</summary>
    int Order { get; }

    /// <summary>
    ///     Returns the records for the requested type and client. A known name with no matching
    ///     records still owns the answer, so the guard must not try a lower-priority source.
    /// </summary>
    ValueTask<LocalHostNameAnswer> FindAsync(
        DnsName name,
        DnsResourceRecordTypeEnum type,
        IPAddress client,
        CancellationToken stoppingToken
    );
}

/// <summary>Result of a local lookup, including the source to record in the query log.</summary>
/// <param name="Exists">Whether this source knows the name, independent of the requested type.</param>
/// <param name="Records">Records to return under the queried name. An empty list for a known name means NODATA.</param>
/// <param name="AnswerSource">How the source obtained the records.</param>
public sealed record LocalHostNameAnswer(
    bool Exists,
    IReadOnlyList<DnsResourceRecord> Records,
    DnsAnswerSourceEnum AnswerSource = DnsAnswerSourceEnum.Server
)
{
    /// <summary>Allows the guard to consult the next source.</summary>
    public static LocalHostNameAnswer NotFound { get; } = new(false, []);
}

/// <summary>Defines precedence for providers registered with <see cref="LocalNetworkGuard"/>.</summary>
public static class LocalHostNameSourceOrder
{
    /// <summary>Names registered by the DHCP server.</summary>
    public const int DhcpRegisteredNames = 100;

    /// <summary>Names from configured hosts files.</summary>
    public const int HostsFiles = 200;

    /// <summary>Names in the configured local domain.</summary>
    public const int LocalDomain = 300;
}
