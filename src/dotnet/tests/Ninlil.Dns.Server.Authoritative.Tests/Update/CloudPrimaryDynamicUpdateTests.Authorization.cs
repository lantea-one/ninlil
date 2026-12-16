using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;
using Xunit;

// Define our namespace.
namespace Ninlil.Dns.Server.Authoritative.Tests.Update;

/// <summary>Exercises per-zone update policies against SQLite using the verified identity supplied by the DNS pipeline.</summary>
public sealed partial class CloudPrimaryDynamicUpdateTests
{
    private const string SecureZone = "secure.example";
    private const string ClaimedName = "host.secure.example";
    private const string OtherHost = "other.secure.example";
    private const string Alice = "alice@EXAMPLE.TEST";
    private const string Bob = "bob@EXAMPLE.TEST";
    private const string Proxy = "dhcp@EXAMPLE.TEST";

    /// <summary>Only the claimant can change its name, including when the request spells it differently.</summary>
    [Fact]
    public async Task UpdateAuthorization_SecondPrincipalTouchesTheSameName_PreservesTheOriginalClaim()
    {
        Assert.Equal(DnsResponseCodeEnum.NoError, await GssAsync(Alice, ARecord(ClaimedName, 1)));
        Assert.Equal(Alice, await OwnerAsync(ClaimedName));
        uint serial = await SerialOfAsync(SecureZone);
        Assert.Equal(
            DnsResponseCodeEnum.Refused,
            await GssAsync(Bob, ARecord("HOST.secure.example.", 2), ARecord(OtherHost, 5))
        );
        Assert.Equal(serial, await SerialOfAsync(SecureZone));
        Assert.Null(await OwnerAsync(OtherHost));
        Assert.DoesNotContain(await RecordsOfAsync(SecureZone), row => row.Name == OtherHost);
        Assert.Equal(DnsResponseCodeEnum.NoError, await GssAsync(Alice, ARecord(ClaimedName, 3)));
        Assert.Equal(2, (await RecordsOfAsync(SecureZone)).Count(row => row.Name == ClaimedName));
    }

    /// <summary>A proxy may change a claimed name while ownership remains with the client.</summary>
    [Fact]
    public async Task UpdateAuthorization_ProxyChangesAnotherPrincipalsName_PreservesTheClaim()
    {
        Assert.Equal(DnsResponseCodeEnum.NoError, await GssAsync(Alice, ARecord(ClaimedName, 1)));
        Assert.Equal(DnsResponseCodeEnum.NoError, await GssAsync(Proxy, ARecord(ClaimedName, 2)));
        Assert.Equal(Alice, await OwnerAsync(ClaimedName));
        Assert.Equal(2, (await RecordsOfAsync(SecureZone)).Count(row => row.Name == ClaimedName));
    }

    /// <summary>Principal comparison uses the complete case-sensitive Kerberos principal; proxies must also pass the zone ACL.</summary>
    [Theory]
    [InlineData("alice@example.test")]
    [InlineData("alice@EXAMPLE.TEST.OTHER")]
    [InlineData("proxy@OTHER")]
    public async Task UpdateAuthorization_PrincipalOutsideTheAllowedPattern_IsRefused(
        string principal
    )
    {
        Assert.Equal(
            DnsResponseCodeEnum.Refused,
            await GssAsync(principal, ARecord(ClaimedName, 1))
        );
        Assert.Null(await OwnerAsync(ClaimedName));
        Assert.Equal(100u, await SerialOfAsync(SecureZone));
    }

    /// <summary>An allowed unsigned sender manages unowned names but cannot partially update a claimed name.</summary>
    [Fact]
    public async Task UpdateAuthorization_UnsignedNetwork_OnlyChangesUnownedNames()
    {
        IPAddress allowed = IPAddress.Parse("::ffff:192.0.2.4");
        IPAddress outside = IPAddress.Parse("192.0.3.4");
        Assert.Equal(
            DnsResponseCodeEnum.Refused,
            await ResolveUpdateAsync(SecureZone, null, null, outside, [ARecord(OtherHost, 1)])
        );
        Assert.Equal(
            DnsResponseCodeEnum.NoError,
            await ResolveUpdateAsync(SecureZone, null, null, allowed, [ARecord(OtherHost, 1)])
        );
        Assert.Null(await OwnerAsync(OtherHost));
        Assert.Equal(DnsResponseCodeEnum.NoError, await GssAsync(Alice, ARecord(ClaimedName, 1)));
        uint serial = await SerialOfAsync(SecureZone);
        // RFC 2136 §3.4.2.1 requires the edits to succeed or fail together.
        Assert.Equal(
            DnsResponseCodeEnum.Refused,
            await ResolveUpdateAsync(
                SecureZone,
                null,
                null,
                allowed,
                [DeleteRrset(OtherHost, DnsResourceRecordTypeEnum.A), ARecord(ClaimedName, 2)]
            )
        );
        Assert.Equal(serial, await SerialOfAsync(SecureZone));
        Assert.Single(await RecordsOfAsync(SecureZone), row => row.Name == OtherHost);
        Assert.Equal(Alice, await OwnerAsync(ClaimedName));
        Assert.Equal(
            DnsResponseCodeEnum.NoError,
            await ResolveUpdateAsync(
                SecureZone,
                null,
                null,
                allowed,
                [DeleteRrset(OtherHost, DnsResourceRecordTypeEnum.A)]
            )
        );
        Assert.DoesNotContain(await RecordsOfAsync(SecureZone), row => row.Name == OtherHost);
    }

    /// <summary>Authorization precedes a prerequisite that would otherwise reveal zone contents.</summary>
    [Fact]
    public async Task UpdateAuthorization_OwnedNameWithFailingPrerequisite_ConcealsThePrerequisiteResult()
    {
        Assert.Equal(DnsResponseCodeEnum.NoError, await GssAsync(Alice, ARecord(ClaimedName, 1)));
        DnsResourceRecord mustExist = new(
            DnsName.Parse(OtherHost),
            DnsResourceRecordTypeEnum.Any,
            DnsClassEnum.Any,
            0,
            []
        );
        Assert.Equal(
            DnsResponseCodeEnum.NxDomain,
            await ResolveUpdateAsync(
                SecureZone,
                "session",
                Alice,
                IPAddress.Loopback,
                [ARecord(ClaimedName, 2)],
                mustExist
            )
        );
        Assert.Equal(
            DnsResponseCodeEnum.Refused,
            await ResolveUpdateAsync(
                SecureZone,
                "session",
                Bob,
                IPAddress.Loopback,
                [ARecord(ClaimedName, 2)],
                mustExist
            )
        );
        Assert.Single(await RecordsOfAsync(SecureZone), row => row.Name == ClaimedName);
    }

    /// <summary>Claims last until deletion of the final RRset by the owner or an authorized HMAC key.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UpdateAuthorization_LastRrsetDeleted_ReleasesNameForANewPrincipal(bool hmac)
    {
        Assert.Equal(
            DnsResponseCodeEnum.NoError,
            await GssAsync(Alice, ARecord(ClaimedName, 1), PtrRecord(ClaimedName))
        );
        Assert.Equal(
            DnsResponseCodeEnum.NoError,
            await GssAsync(Alice, DeleteRrset(ClaimedName, DnsResourceRecordTypeEnum.Ptr))
        );
        Assert.Equal(Alice, await OwnerAsync(ClaimedName));
        DnsResourceRecord last = DeleteRrset(ClaimedName, DnsResourceRecordTypeEnum.A);
        Assert.Equal(
            DnsResponseCodeEnum.NoError,
            hmac ? await UpdateAsync(SecureZone, UpdateKey, last) : await GssAsync(Alice, last)
        );
        Assert.Null(await OwnerAsync(ClaimedName));
        Assert.Equal(DnsResponseCodeEnum.NoError, await GssAsync(Bob, ARecord(ClaimedName, 2)));
        Assert.Equal(Bob, await OwnerAsync(ClaimedName));
    }

    /// <summary>Two principals competing for a free name leave one claim, record and serial increment.</summary>
    [Fact]
    public async Task UpdateAuthorization_ConcurrentClaims_OnlyTheWinnerChangesTheZone()
    {
        TaskCompletionSource start = new(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<DnsResponseCodeEnum> Claim(string principal, byte address)
        {
            await start.Task;
            return await GssAsync(principal, ARecord(ClaimedName, address));
        }
        Task<DnsResponseCodeEnum>[] requests = [Claim(Alice, 1), Claim(Bob, 2)];
        start.SetResult();
        DnsResponseCodeEnum[] replies = await Task.WhenAll(requests);
        Assert.Single(replies, result => result == DnsResponseCodeEnum.NoError);
        Assert.Single(replies, result => result == DnsResponseCodeEnum.Refused);
        Assert.Equal(
            replies[0] == DnsResponseCodeEnum.NoError ? Alice : Bob,
            await OwnerAsync(ClaimedName)
        );
        Assert.Single(await RecordsOfAsync(SecureZone), row => row.Name == ClaimedName);
        Assert.Equal(101u, await SerialOfAsync(SecureZone));
    }

    /// <summary>Revoking a Kerberos ACL applies immediately even while the answering cache has the old policy.</summary>
    [Fact]
    public async Task UpdateAuthorization_AfterRevocation_UsesTheCurrentPrimaryPolicy()
    {
        Assert.Equal(DnsResponseCodeEnum.NoError, await GssAsync(Alice, ARecord(ClaimedName, 1)));
        await using (AsyncServiceScope scope = _host.Services.CreateAsyncScope())
        {
            IZoneRepository zones = scope.ServiceProvider.GetRequiredService<IZoneRepository>();
            ZoneEntity zone = await zones.GetByIdAsync(_zoneIds[SecureZone]);
            zone.GssUpdatePrincipals = [];
            zones.Update(zone);
            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        }
        Assert.Contains(
            "*@EXAMPLE.TEST",
            _zoneCache.FindZone(DnsName.Parse(SecureZone)).Zone.GssUpdatePrincipals
        );
        Assert.Equal(DnsResponseCodeEnum.Refused, await GssAsync(Alice, ARecord(ClaimedName, 2)));
        Assert.Single(await RecordsOfAsync(SecureZone), row => row.Name == ClaimedName);
    }

    /// <summary>Authorization of one name cannot remove an unrelated record whose type lacks a zone codec.</summary>
    [Fact]
    public async Task UpdateAuthorization_HmacEditsAnotherName_PreservesAnUnrelatedOpaqueRecord()
    {
        Guid recordId = Guid.NewGuid();
        await using (AsyncServiceScope scope = _host.Services.CreateAsyncScope())
        {
            await scope
                .ServiceProvider.GetRequiredService<IRecordRepository>()
                .AddAsync(
                    new RecordEntity
                    {
                        Id = recordId,
                        ZoneId = _zoneIds[SecureZone],
                        Name = OtherHost,
                        Type = (DnsResourceRecordTypeEnum)65280,
                        Class = DnsClassEnum.Internet,
                        TimeToLiveSeconds = 60,
                        DataJson = "{}",
                        CreatedAtUtc = DateTimeOffset.UtcNow,
                    }
                );
            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        }
        Assert.Equal(
            DnsResponseCodeEnum.NoError,
            await UpdateAsync(SecureZone, UpdateKey, ARecord(ClaimedName, 1))
        );
        Assert.Contains(await RecordsOfAsync(SecureZone), row => row.Id == recordId);
    }

    /// <summary>An identical secure add can claim an existing unowned name without changing the DNS answer.</summary>
    [Fact]
    public async Task UpdateAuthorization_SecureAddMatchesUnownedRecord_ClaimsWithoutAdvancingSerial()
    {
        Assert.Equal(
            DnsResponseCodeEnum.NoError,
            await UpdateAsync(SecureZone, UpdateKey, ARecord(ClaimedName, 1))
        );
        uint serial = await SerialOfAsync(SecureZone);
        Assert.Null(await OwnerAsync(ClaimedName));
        Assert.Equal(DnsResponseCodeEnum.NoError, await GssAsync(Alice, ARecord(ClaimedName, 1)));
        Assert.Equal(Alice, await OwnerAsync(ClaimedName));
        Assert.Equal(serial, await SerialOfAsync(SecureZone));
        Assert.Single(await RecordsOfAsync(SecureZone), row => row.Name == ClaimedName);
    }

    /// <summary>Alternate DNS escape spellings of a stored name must share one ownership claim.</summary>
    [Fact]
    public async Task UpdateAuthorization_EscapedStoredName_ClaimsTheSameDnsName()
    {
        Assert.Equal(
            DnsResponseCodeEnum.NoError,
            await UpdateAsync(SecureZone, UpdateKey, ARecord(ClaimedName, 1))
        );
        await using (AsyncServiceScope scope = _host.Services.CreateAsyncScope())
        {
            IRecordRepository records =
                scope.ServiceProvider.GetRequiredService<IRecordRepository>();
            RecordEntity record = Assert.Single(
                await records.FindByNameAsync(
                    _zoneIds[SecureZone],
                    ClaimedName,
                    DnsResourceRecordTypeEnum.A
                )
            );
            record.Name = @"\104ost.secure.example";
            records.Update(record);
            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        }
        Assert.Equal(DnsResponseCodeEnum.NoError, await GssAsync(Alice, ARecord(ClaimedName, 1)));
        Assert.Equal(Alice, await OwnerAsync(ClaimedName));
        Assert.Equal(DnsResponseCodeEnum.Refused, await GssAsync(Bob, ARecord(ClaimedName, 2)));
        Assert.Equal(@"literal\.", DnsNameOwnerEntity.NormalizeName(@"literal\.."));
    }

    private Task<DnsResponseCodeEnum> GssAsync(
        string principal,
        params DnsResourceRecord[] updates
    ) => UpdateAsAsync(SecureZone, "session", principal, updates);

    private async Task<string> OwnerAsync(string name)
    {
        await using AsyncServiceScope scope = _host.Services.CreateAsyncScope();
        return (
            await scope
                .ServiceProvider.GetRequiredService<IDnsNameOwnerRepository>()
                .GetAsync(_zoneIds[SecureZone], name)
        )?.Principal;
    }
}
