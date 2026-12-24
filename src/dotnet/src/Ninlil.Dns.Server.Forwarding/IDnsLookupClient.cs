using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Server.Core.Forwarding;

// Define our namespace.
namespace Ninlil.Dns.Server.Forwarding;

/// <summary>Sends one administrative DNS lookup directly to the selected resolver.</summary>
public interface IDnsLookupClient
{
    /// <summary>
    ///     Exchanges a standard DNS question with a resolved endpoint. A plain lookup can
    ///     request TCP explicitly. The caller supplies a deadline covering the entire exchange.
    /// </summary>
    Task<DnsMessage> QueryAsync(
        UpstreamForwarderDefinition definition,
        DnsMessage query,
        bool tcpOnly,
        CancellationToken stoppingToken
    );
}
