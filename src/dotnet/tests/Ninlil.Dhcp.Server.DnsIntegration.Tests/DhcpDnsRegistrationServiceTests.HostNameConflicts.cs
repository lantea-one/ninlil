using Ninlil.Dhcp.Data.Abstractions.Entity;
using Ninlil.Dhcp.Data.Abstractions.Enum;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Data.Abstractions.Entity;
using Xunit;

// Define our namespace.
namespace Ninlil.Dhcp.Server.DnsIntegration.Tests;

/// <summary>Exercises conflict policies through the same SQLite records and lease writes used in production.</summary>
public sealed partial class DhcpDnsRegistrationServiceTests
{
    // The UTF-8 client identifier hashes to 33b429c7… . Keep the expected bytes independent of the implementation.
    private const string SuffixClientIdentifier = "22:22:22:22:22:22";
    private const string ExpectedSuffix = "33b429";

    /// <summary>A second active client gets the deterministic name and keeps its original record on renewal.</summary>
    [Fact]
    public async Task HandleLeaseChangeAsync_WithANameHeldByAnActiveLease_KeepsTheSuffixedNameOnRenewal()
    {
        Guid zoneId = await SeedForwardZoneAsync("example.test");
        DhcpScopeEntity scope = await SeedDhcpScopeAsync("lan", zoneId);
        await SetHostNameConflictPolicyAsync(scope, DhcpHostNameConflictPolicyEnum.AppendSuffix);
        LeaseEntity first = await SeedLeaseAsync(scope, "192.0.2.40", "printer");
        await CreateService().HandleLeaseChangeAsync(first.Id, DhcpLeaseChangeKindEnum.Granted);
        LeaseEntity second = await SeedLeaseAsync(
            scope,
            "192.0.2.41",
            "printer",
            clientIdentifier: SuffixClientIdentifier
        );

        DhcpDnsRegistrationResult registered = await CreateService()
            .HandleLeaseChangeAsync(second.Id, DhcpLeaseChangeKindEnum.Granted);

        string expectedName = $"printer-{ExpectedSuffix}.example.test";
        Assert.False(registered.WasSkipped);
        Assert.Equal(expectedName, registered.OwnerName);
        IReadOnlyList<RecordEntity> records = await GetManagedRecordsAsync(zoneId);
        RecordEntity record = Assert.Single(records, row => row.Name == expectedName);
        Assert.Equal(AData("192.0.2.41"), record.DataJson);
        Assert.Equal(
            AData("192.0.2.40"),
            Assert.Single(records, row => row.Name == "printer.example.test").DataJson
        );

        DhcpDnsRegistrationResult renewed = await CreateService()
            .HandleLeaseChangeAsync(second.Id, DhcpLeaseChangeKindEnum.Granted);

        Assert.Equal(expectedName, renewed.OwnerName);
        Assert.Equal(
            record.Id,
            Assert.Single(await GetManagedRecordsAsync(zoneId), row => row.Name == expectedName).Id
        );

        await SetStateAsync(first, LeaseStateEnum.Released);
        await CreateService().HandleLeaseChangeAsync(first.Id, DhcpLeaseChangeKindEnum.Released);
        DhcpDnsRegistrationResult renewedAfterRelease = await CreateService()
            .HandleLeaseChangeAsync(second.Id, DhcpLeaseChangeKindEnum.Granted);

        Assert.Equal(expectedName, renewedAfterRelease.OwnerName);
        Assert.Equal(record.Id, Assert.Single(await GetManagedRecordsAsync(zoneId)).Id);
    }

    /// <summary>A static record keeps its owner even when the requested label fills all 63 octets.</summary>
    [Fact]
    public async Task HandleLeaseChangeAsync_WithAStaticNameAtTheLabelLimit_TruncatesForTheSuffix()
    {
        Guid zoneId = await SeedForwardZoneAsync("example.test");
        DhcpScopeEntity scope = await SeedDhcpScopeAsync("lan", zoneId);
        await SetHostNameConflictPolicyAsync(scope, DhcpHostNameConflictPolicyEnum.AppendSuffix);
        string label = new('a', 63);
        string owner = $"{label}.example.test";
        await SeedRecordAsync(
            zoneId,
            owner,
            DnsResourceRecordTypeEnum.A,
            AData("192.0.2.200"),
            null
        );
        LeaseEntity lease = await SeedLeaseAsync(
            scope,
            "192.0.2.41",
            label,
            clientIdentifier: SuffixClientIdentifier
        );

        DhcpDnsRegistrationResult result = await CreateService()
            .HandleLeaseChangeAsync(lease.Id, DhcpLeaseChangeKindEnum.Granted);

        Assert.False(result.WasSkipped);
        string expected = $"{label[..56]}-{ExpectedSuffix}.example.test";
        Assert.Equal(expected, result.OwnerName);
        Assert.Equal(expected, Assert.Single(await GetManagedRecordsAsync(zoneId)).Name);
        Assert.Equal(
            AData("192.0.2.200"),
            Assert
                .Single(await _recordRepository.ListByZoneIdAsync(zoneId), row => row.Name == owner)
                .DataJson
        );
    }

    /// <summary>Neither static data nor an active client at the alternate owner may be displaced.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HandleLeaseChangeAsync_WithBothNamesTaken_RefusesWithoutReplacingTheAlternate(
        bool liveHolder
    )
    {
        Guid zoneId = await SeedForwardZoneAsync("example.test");
        DhcpScopeEntity scope = await SeedDhcpScopeAsync("lan", zoneId);
        await SetHostNameConflictPolicyAsync(scope, DhcpHostNameConflictPolicyEnum.AppendSuffix);
        await SeedRecordAsync(
            zoneId,
            "printer.example.test",
            DnsResourceRecordTypeEnum.A,
            AData("192.0.2.200"),
            null
        );
        string label = $"printer-{ExpectedSuffix}";
        string alternate = $"{label}.example.test";
        if (liveHolder)
        {
            LeaseEntity first = await SeedLeaseAsync(scope, "192.0.2.40", label);
            await CreateService().HandleLeaseChangeAsync(first.Id, DhcpLeaseChangeKindEnum.Granted);
        }
        else
            await SeedRecordAsync(
                zoneId,
                alternate,
                DnsResourceRecordTypeEnum.A,
                AData("192.0.2.40"),
                null
            );
        LeaseEntity second = await SeedLeaseAsync(
            scope,
            "192.0.2.41",
            "printer",
            clientIdentifier: SuffixClientIdentifier
        );
        CapturingLogger logger = new();

        DhcpDnsRegistrationResult result = await CreateService(logger)
            .HandleLeaseChangeAsync(second.Id, DhcpLeaseChangeKindEnum.Granted);

        Assert.True(result.WasRefused);
        Assert.Equal(alternate, result.OwnerName);
        Assert.Contains(alternate, Assert.Single(logger.Warnings));
        RecordEntity kept = Assert.Single(
            await _recordRepository.ListByZoneIdAsync(zoneId),
            row => row.Name == alternate
        );
        Assert.Equal(AData("192.0.2.40"), kept.DataJson);
    }

    /// <summary>Returning to Refuse leaves the stored record until the next event evaluates the policy.</summary>
    [Fact]
    public async Task HandleLeaseChangeAsync_AfterSwitchingToRefuse_RemovesTheAlternateAtTheNextEvent()
    {
        Guid zoneId = await SeedForwardZoneAsync("example.test");
        DhcpScopeEntity scope = await SeedDhcpScopeAsync("lan", zoneId);
        await SetHostNameConflictPolicyAsync(scope, DhcpHostNameConflictPolicyEnum.AppendSuffix);
        await SeedRecordAsync(
            zoneId,
            "printer.example.test",
            DnsResourceRecordTypeEnum.A,
            AData("192.0.2.200"),
            null
        );
        LeaseEntity lease = await SeedLeaseAsync(
            scope,
            "192.0.2.41",
            "printer",
            clientIdentifier: SuffixClientIdentifier
        );
        await CreateService().HandleLeaseChangeAsync(lease.Id, DhcpLeaseChangeKindEnum.Granted);

        await SetHostNameConflictPolicyAsync(scope, DhcpHostNameConflictPolicyEnum.Refuse);

        Assert.Equal(
            $"printer-{ExpectedSuffix}.example.test",
            Assert.Single(await GetManagedRecordsAsync(zoneId)).Name
        );
        DhcpDnsRegistrationResult result = await CreateService()
            .HandleLeaseChangeAsync(lease.Id, DhcpLeaseChangeKindEnum.Granted);
        Assert.True(result.WasRefused);
        Assert.Equal("printer.example.test", result.OwnerName);
        Assert.Empty(await GetManagedRecordsAsync(zoneId));
    }

    /// <summary>The alternate stays within the total wire length or is refused when it cannot fit.</summary>
    [Theory]
    [InlineData(52, false)]
    [InlineData(53, true)]
    public async Task HandleLeaseChangeAsync_WithALongZone_RespectsTheWireNameLimit(
        int lastLabelLength,
        bool refuse
    )
    {
        string longLabel = new('a', 63);
        string zone = $"{longLabel}.{longLabel}.{longLabel}.{new string('z', lastLabelLength)}";
        Guid zoneId = await SeedForwardZoneAsync(zone);
        DhcpScopeEntity scope = await SeedDhcpScopeAsync("lan", zoneId);
        await SetHostNameConflictPolicyAsync(scope, DhcpHostNameConflictPolicyEnum.AppendSuffix);
        string owner = $"printer.{zone}";
        await SeedRecordAsync(
            zoneId,
            owner,
            DnsResourceRecordTypeEnum.A,
            AData("192.0.2.200"),
            null
        );
        LeaseEntity lease = await SeedLeaseAsync(
            scope,
            "192.0.2.41",
            "printer",
            clientIdentifier: SuffixClientIdentifier
        );

        DhcpDnsRegistrationResult result = await CreateService()
            .HandleLeaseChangeAsync(lease.Id, DhcpLeaseChangeKindEnum.Granted);

        Assert.Equal(refuse, result.WasRefused);
        if (refuse)
        {
            Assert.Equal(owner, result.OwnerName);
            Assert.Empty(await GetManagedRecordsAsync(zoneId));
        }
        else
        {
            string expected = $"p-{ExpectedSuffix}.{zone}";
            Assert.Equal(expected, result.OwnerName);
            Assert.Equal(DnsName.MaximumWireLength, DnsName.Parse(expected).WireLength);
            Assert.Equal(expected, Assert.Single(await GetManagedRecordsAsync(zoneId)).Name);
        }
    }

    private async Task SetHostNameConflictPolicyAsync(
        DhcpScopeEntity scope,
        DhcpHostNameConflictPolicyEnum policy
    )
    {
        scope.HostNameConflictPolicy = policy;
        _scopeRepository.Update(scope);
        await _unitOfWork.SaveChangesAsync();
    }
}
