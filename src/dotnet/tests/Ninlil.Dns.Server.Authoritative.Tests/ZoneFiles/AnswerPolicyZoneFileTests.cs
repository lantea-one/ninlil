using Microsoft.Extensions.DependencyInjection;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Server.Authoritative.Journal;
using Ninlil.Dns.Server.Authoritative.Tests.Transfer;
using Ninlil.Dns.Server.Authoritative.ZoneFiles;

// Define our namespace.
namespace Ninlil.Dns.Server.Authoritative.Tests.ZoneFiles;

/// <summary>Exercises master-file imports and exports with public and private addresses in SQLite.</summary>
public sealed class AnswerPolicyZoneFileTests
{
    /// <summary>Export and replace operate on public rows even when a private row shares an owner.</summary>
    [Fact]
    public async Task ZoneFile_AnswerPolicyAddress_RemainsPrivateAcrossReplace()
    {
        await using TsigTransferHost host = await TsigTransferHost.CreateAsync(100);
        await using AsyncServiceScope scope = host.Services.CreateAsyncScope();
        IRecordRepository rows = scope.ServiceProvider.GetRequiredService<IRecordRepository>();
        Guid zoneId = (
            await scope
                .ServiceProvider.GetRequiredService<IZoneRepository>()
                .FindByNameAsync(TsigTransferHost.ZoneName)
        ).Id;
        RecordEntity row = Assert.Single(
            await rows.FindByNameAsync(
                zoneId,
                $"host1.{TsigTransferHost.ZoneName}",
                DnsResourceRecordTypeEnum.A
            )
        );
        await scope
            .ServiceProvider.GetRequiredService<IZoneUpdateService>()
            .ApplyRecordEditAsync(zoneId, row.Id, r => r.FailoverPriority = 3);
        ZoneFileImportService files =
            scope.ServiceProvider.GetRequiredService<ZoneFileImportService>();
        string text = await files.ExportAsync(zoneId, default);
        Assert.DoesNotContain("192.0.2.1", text);
        await files.ImportAsync(zoneId, text, null, ZoneFileImportMode.Replace, false, default);
        await using (AsyncServiceScope check = host.Services.CreateAsyncScope())
        {
            RecordEntity remaining = await check
                .ServiceProvider.GetRequiredService<IRecordRepository>()
                .GetByIdAsync(row.Id);
            Assert.NotNull(remaining);
            Assert.Equal(3, remaining.FailoverPriority);
        }
        // A master-file entry explicitly creates a public record even if its wire data matches the private row.
        await files.ImportAsync(
            zoneId,
            text + $"\n{row.Name}. 3600 IN A 192.0.2.1\n",
            null,
            ZoneFileImportMode.Merge,
            false,
            default
        );
        await using AsyncServiceScope verify = host.Services.CreateAsyncScope();
        IReadOnlyList<RecordEntity> records = await verify
            .ServiceProvider.GetRequiredService<IRecordRepository>()
            .FindByNameAsync(zoneId, row.Name, DnsResourceRecordTypeEnum.A);
        Assert.Equal(2, records.Count);
        Assert.Single(records, r => r.FailoverPriority == 3);
        Assert.Single(records, r => !r.HasAnswerPolicy());
    }
}
