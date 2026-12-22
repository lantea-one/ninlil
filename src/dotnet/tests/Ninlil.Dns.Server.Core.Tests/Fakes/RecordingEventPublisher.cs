using Ninlil.Dns.Server.Core.Events;

// Define our namespace.
namespace Ninlil.Dns.Server.Core.Tests.Fakes;

/// <summary>
///     This class records every event published to it, in order, instead of dispatching it, so
///     a test can assert on what was published.
/// </summary>
public sealed class RecordingEventPublisher : IDnsServerEventPublisher
{
    /// <summary>
    ///     Contains every event in publication order for assertions after the fixture runs.
    /// </summary>
    public List<IDnsServerEvent> Published { get; } = [];

    /// <summary>
    ///     Records the event under a lock instead of scheduling subscribers.
    /// </summary>
    public void Publish(IDnsServerEvent domainEvent)
    {
        lock (Published)
            Published.Add(domainEvent);
    }
}
