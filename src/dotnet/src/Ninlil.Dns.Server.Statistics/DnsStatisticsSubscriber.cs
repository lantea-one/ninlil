using Microsoft.Extensions.Options;
using Ninlil.Dns.Server.Core.Events;
using Ninlil.Dns.Server.QueryLog;

// Define our namespace.
namespace Ninlil.Dns.Server.Statistics;

/// <summary>
///     Records local answers under the query-log privacy setting, even when query logging is off.
///     The event dispatcher excludes broker-originated answers from this subscriber.
/// </summary>
internal sealed class DnsStatisticsSubscriber(
    DnsStatisticsAccumulator accumulator,
    IOptionsMonitor<QueryLoggingOptions> queryLogging
) : IDnsServerEventSubscriber<DnsQueryAnsweredEvent>
{
    /// <inheritdoc />
    public ValueTask HandleAsync(DnsQueryAnsweredEvent domainEvent, CancellationToken stoppingToken)
    {
        accumulator.Record(domainEvent, queryLogging.CurrentValue.PrivacyLevel);
        return ValueTask.CompletedTask;
    }
}
