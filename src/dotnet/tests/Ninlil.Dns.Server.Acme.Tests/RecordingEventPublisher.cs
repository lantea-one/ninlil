using Ninlil.Dns.Server.Core.Events;

// Define our namespace.
namespace Ninlil.Dns.Server.Acme.Tests;

/// <summary>
///     This class records every published event, in order, instead of dispatching it. Other
///     test projects have the same small fake; it is copied rather than shared because it is
///     trivial.
/// </summary>
public sealed class RecordingEventPublisher : IDnsServerEventPublisher
{
    /// <summary>
    ///     Keeps the emitted events in publication order for assertions on renewal outcomes.
    /// </summary>
    public List<IDnsServerEvent> Published { get; } = [];

    /// <summary>
    ///     Appends each event instead of dispatching it to subscribers.
    /// </summary>
    public void Publish(IDnsServerEvent domainEvent) => Published.Add(domainEvent);
}
