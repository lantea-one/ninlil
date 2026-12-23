using System.Net;
using System.Net.Sockets;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Server.Core.Events;

// Define our namespace.
namespace Ninlil.Dns.Server.Nftables;

/// <summary>Identifies a pre-existing set in the current network namespace.</summary>
internal sealed record NftablesTarget(string Family, string Table, string Set);

/// <summary>Queues a single element without waiting for the kernel on the event dispatcher.</summary>
internal interface INftablesSetWriter
{
    /// <summary>Requests an idempotent set insertion.</summary>
    void Add(NftablesTarget target, IPAddress address);
}

/// <summary>Routes addresses from local DNS answers to the configured set writer.</summary>
internal sealed class NftablesSubscriber
    : IDnsServerEventSubscriber<DnsQueryAnsweredEvent>,
        IDnsAnswerAddressPolicy
{
    private readonly INftablesSetWriter writer;
    private readonly Dictionary<string, HashSet<NftablesTarget>> ipv4 = new(
        StringComparer.OrdinalIgnoreCase
    );
    private readonly Dictionary<string, HashSet<NftablesTarget>> ipv6 = new(
        StringComparer.OrdinalIgnoreCase
    );

    /// <summary>Compiles the startup rules once. A duplicated mapping cannot multiply requests.</summary>
    public NftablesSubscriber(NftablesOptions options, INftablesSetWriter writer)
    {
        this.writer = writer;
        if (!options.Enable)
            return;

        foreach (NftablesRule rule in options.Rules)
        {
            string name = DnsName.Parse(rule.Domain).ToString();
            Map(ipv4, rule.IPv4Set);
            Map(ipv6, rule.IPv6Set);

            void Map(Dictionary<string, HashSet<NftablesTarget>> destinations, string set)
            {
                if (string.IsNullOrEmpty(set))
                    return;
                if (!destinations.TryGetValue(name, out HashSet<NftablesTarget> targets))
                    destinations.Add(name, targets = []);
                targets.Add(new NftablesTarget(rule.Family, rule.Table, set));
            }
        }
    }

    /// <inheritdoc />
    public bool ShouldCapture(DnsName name) =>
        ipv4.ContainsKey(name.ToString()) || ipv6.ContainsKey(name.ToString());

    /// <inheritdoc />
    public ValueTask HandleAsync(DnsQueryAnsweredEvent domainEvent, CancellationToken stoppingToken)
    {
        if (
            domainEvent
            is not {
                Opcode: DnsOpcodeEnum.Query,
                QueriedName: { } name,
                ResponseCode: DnsResponseCodeEnum.NoError,
                AnswerSource: not (DnsAnswerSourceEnum.Blocked or DnsAnswerSourceEnum.ZoneTransfer),
                BlockKind: null,
                LocalAnswerAddresses.Count: > 0
            }
        )
            return ValueTask.CompletedTask;

        if (!name.EndsWith('.'))
            name += ".";
        foreach (IPAddress address in domainEvent.LocalAnswerAddresses)
        {
            var mappings = address.AddressFamily == AddressFamily.InterNetwork ? ipv4 : ipv6;
            if (!mappings.TryGetValue(name, out HashSet<NftablesTarget> targets))
                continue;
            foreach (NftablesTarget target in targets)
            {
                stoppingToken.ThrowIfCancellationRequested();
                writer.Add(target, address);
            }
        }
        return ValueTask.CompletedTask;
    }
}
