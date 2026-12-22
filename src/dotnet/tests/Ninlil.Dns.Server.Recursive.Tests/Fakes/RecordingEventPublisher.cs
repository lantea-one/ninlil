using Ninlil.Dns.Server.Core.Events;

namespace Ninlil.Dns.Server.Recursive.Tests.Fakes;

/// <summary>
///     This class records every event published to it, in order, instead of dispatching it,
///     so tests can assert on cache eviction events.
/// </summary>
public sealed class RecordingEventPublisher : IDnsServerEventPublisher
{
    /// <summary>Supplies events in publication order for assertions.</summary>
    public List<IDnsServerEvent> Published { get; } = [];

    /// <summary>Records the event for later assertions.</summary>
    public void Publish(IDnsServerEvent domainEvent) => Published.Add(domainEvent);
}
