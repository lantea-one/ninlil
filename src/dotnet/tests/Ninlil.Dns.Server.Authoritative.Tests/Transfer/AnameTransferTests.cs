using Microsoft.Extensions.DependencyInjection;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;

// Define our namespace.
namespace Ninlil.Dns.Server.Authoritative.Tests.Transfer;

/// <summary>Runs a signed AXFR against a primary with an apex ANAME and a local address target.</summary>
public sealed class AnameTransferTests
{
    /// <summary>The transfer contains only the two SOA delimiters and five stored addresses.</summary>
    [Fact]
    public async Task Transfer_ApexAlias_ExcludesAliasAndSynthesizedAddresses()
    {
        await using TsigTransferHost host = await TsigTransferHost.CreateAsync();
        await using (AsyncServiceScope scope = host.Services.CreateAsyncScope())
        {
            IZoneRepository zones = scope.ServiceProvider.GetRequiredService<IZoneRepository>();
            ZoneEntity zone = await zones.FindByNameAsync(TsigTransferHost.ZoneName);
            zone.AnameTarget = $"host1.{zone.Name}.";
            zones.Update(zone);
            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        }
        string key = await host.AddKeyAsync();
        var (request, raw, offset) = await host.SignedQueryAsync(
            TsigTransferHost.ZoneName,
            DnsResourceRecordTypeEnum.Axfr,
            key
        );
        List<DnsMessage> messages = await host.TransferAsync(request, raw, offset);
        Assert.All(
            messages,
            message => Assert.Equal(DnsResponseCodeEnum.NoError, message.ResponseCode)
        );
        DnsResourceRecord[] records = [.. messages.SelectMany(m => m.Answers)];
        Assert.Equal(7, records.Length);
        Assert.Equal(DnsResourceRecordTypeEnum.Soa, records[0].Type);
        Assert.Equal(DnsResourceRecordTypeEnum.Soa, records[^1].Type);
        Assert.All(
            records[1..^1],
            r =>
            {
                Assert.Equal(DnsResourceRecordTypeEnum.A, r.Type);
                Assert.NotEqual(DnsName.Parse(TsigTransferHost.ZoneName), r.Name);
            }
        );
    }
}
