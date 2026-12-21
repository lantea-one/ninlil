// Define our namespace.
namespace Ninlil.Dns.Server.Core.Events;

/// <summary>
///     Notifies subscribers when a favourite device reports a different IP address for an identity.
///     The event includes the observed identity so a receiver need not query the registry.
/// </summary>
/// <param name="OccurredAtUtc">The UTC time of the transition.</param>
/// <param name="ClientId">The device identifier in the local registry.</param>
/// <param name="DisplayName">The operator's name for the device, if assigned.</param>
/// <param name="ClientIdentifier">The address identity, such as a MAC address or DUID.</param>
/// <param name="Address">The observed IP address, if known.</param>
public sealed record ClientAddressChangedEvent(
    DateTimeOffset OccurredAtUtc,
    Guid ClientId,
    string DisplayName,
    string ClientIdentifier,
    string Address
) : IDnsServerEvent;
