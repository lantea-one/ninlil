using Ninlil.Dns.Server.Core.Events;

namespace Ninlil.Dns.Server.Forwarding.Tests.Fakes;

/// <summary>
///     This class captures every event published to it instead of dispatching it anywhere.
/// </summary>
public sealed class RecordingEventPublisher : IDnsServerEventPublisher
{
    /// <summary>
    ///     Keeps the test's emitted events in an inspectable collection.
    /// </summary>
    public List<IDnsServerEvent> Published { get; } = [];

    /// <summary>
    ///     Captures an event in memory instead of dispatching it.
    /// </summary>
    public void Publish(IDnsServerEvent domainEvent)
    {
        lock (Published)
            Published.Add(domainEvent);
    }
}
