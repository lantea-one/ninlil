using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Server.Core.Events;
using Ninlil.Dns.Server.Core.Events.Broker;

// Define our namespace.
namespace Ninlil.Dns.Server.Core.Tests.EventBus;

/// <summary>
///     This class checks <see cref="DnsServerEventTypeRegistry" /> by reflection over the Core
///     assembly: every concrete event type must be classified, so a new event class cannot skip
///     the registry.
/// </summary>
public class DnsServerEventTypeRegistryTests
{
    private static IEnumerable<Type> AllEventTypes() =>
        typeof(IDnsServerEvent)
            .Assembly.GetTypes()
            .Where(type =>
                !type.IsAbstract
                && !type.IsInterface
                && typeof(IDnsServerEvent).IsAssignableFrom(type)
            );

    /// <summary>Lease consumers can construct and deconstruct the three core values independently of notification details.</summary>
    [Fact]
    public void DhcpLeaseChanged_WithoutOptionalDetails_PreservesTheLeaseContract()
    {
        Guid id = Guid.NewGuid();
        DhcpLeaseChangedEvent lease = new(
            DateTimeOffset.UnixEpoch,
            id,
            DhcpLeaseChangeKindEnum.Granted
        );
        var (time, leaseId, kind) = lease;
        Assert.Equal(DateTimeOffset.UnixEpoch, time);
        Assert.Equal(id, leaseId);
        Assert.Equal(DhcpLeaseChangeKindEnum.Granted, kind);
        Assert.Null(lease.IpAddress);
    }

    /// <summary>
    ///     Comparing reflection results against the registry catches both missing and unexpected
    ///     event types.
    /// </summary>
    [Fact]
    public void RegisteredTypes_CoverEveryConcreteEventType()
    {
        string[] missing =
        [
            .. AllEventTypes()
                .Where(type => !DnsServerEventTypeRegistry.TryGetName(type, out _))
                .Select(type => type.Name),
        ];

        Assert.Empty(missing);
        Assert.Equal(AllEventTypes().Count(), DnsServerEventTypeRegistry.RegisteredTypes.Count);
    }

    /// <summary>
    ///     Every registered event has a unique name that resolves back to the same type.
    /// </summary>
    [Fact]
    public void GetType_OfEveryName_RoundTripsAndNamesAreUnique()
    {
        List<string> names = [];

        foreach (Type type in AllEventTypes())
        {
            Assert.True(DnsServerEventTypeRegistry.TryGetName(type, out string name), type.Name);
            Assert.Equal(type, DnsServerEventTypeRegistry.GetType(name));
            names.Add(name);
        }

        Assert.Equal(names.Count, names.Distinct(StringComparer.Ordinal).Count());
    }

    /// <summary>
    ///     Representative existing broker names continue to resolve to their original event types.
    /// </summary>
    [Theory]
    [InlineData("DnsQueryReceived", typeof(DnsQueryReceivedEvent))]
    [InlineData("DnsQueryAnswered", typeof(DnsQueryAnsweredEvent))]
    [InlineData("DnsZoneChanged", typeof(DnsZoneChangedEvent))]
    [InlineData("DnsCacheEvicted", typeof(DnsCacheEvictedEvent))]
    [InlineData("DnssecZoneResigningCompleted", typeof(DnssecZoneResigningCompletedEvent))]
    [InlineData("AcmeCertificateRenewalSucceeded", typeof(AcmeCertificateRenewalSucceededEvent))]
    [InlineData("AcmeCertificateRenewalFailed", typeof(AcmeCertificateRenewalFailedEvent))]
    [InlineData("CloudDnsZoneSyncFailed", typeof(CloudDnsZoneSyncFailedEvent))]
    [InlineData("TrustAnchorRollover", typeof(TrustAnchorRolloverEvent))]
    [InlineData("ClientDiscovered", typeof(ClientDiscoveredEvent))]
    [InlineData("ClientWentOffline", typeof(ClientWentOfflineEvent))]
    [InlineData("ClientCameOnline", typeof(ClientCameOnlineEvent))]
    [InlineData("ClientAddressChanged", typeof(ClientAddressChangedEvent))]
    [InlineData("DhcpLeaseChanged", typeof(DhcpLeaseChangedEvent))]
    public void GetType_OfAnExistingName_IsUnchanged(string name, Type expected) =>
        Assert.Equal(expected, DnsServerEventTypeRegistry.GetType(name));

    /// <summary>
    ///     Settings changes are process-local and never get a broker delivery flag.
    /// </summary>
    [Fact]
    public void ClusterConfigSettingsChanged_NeverCrossesTheBroker() =>
        Assert.False(
            DnsServerEventTypeRegistry
                .GetDeliveryFlags(typeof(ClusterConfigSettingsChangedEvent))
                .HasFlag(DnsServerEventDeliveryFlags.CrossesBroker)
        );

    /// <summary>
    ///     Only query receive and query answer notifications may be dropped under queue pressure.
    /// </summary>
    [Fact]
    public void OnlyTheTwoQueryEvents_AreLossy()
    {
        string[] lossy =
        [
            .. AllEventTypes()
                .Where(type =>
                    DnsServerEventTypeRegistry
                        .GetDeliveryFlags(type)
                        .HasFlag(DnsServerEventDeliveryFlags.Lossy)
                )
                .Select(type => type.Name)
                .Order(StringComparer.Ordinal),
        ];

        Assert.Equal([nameof(DnsQueryAnsweredEvent), nameof(DnsQueryReceivedEvent)], lossy);
    }

    /// <summary>
    ///     An arbitrary type has no event delivery flags when it is absent from the registry.
    /// </summary>
    [Fact]
    public void GetDeliveryFlags_OfAnUnknownType_IsNone() =>
        Assert.Equal(
            DnsServerEventDeliveryFlags.None,
            DnsServerEventTypeRegistry.GetDeliveryFlags(typeof(string))
        );
}
