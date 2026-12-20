using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Common.Wire.Records;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Data.EntityFrameworkCore;
using Ninlil.Dns.Data.EntityFrameworkCore.Extension;
using Ninlil.Dns.Server.Authoritative.Cache;
using Ninlil.Dns.Server.Authoritative.Hygiene;
using Ninlil.Dns.Server.Authoritative.Refresh;
using Ninlil.Dns.Server.Core.Hygiene;

// Define our namespace.
namespace Ninlil.Dns.Server.Authoritative.Tests;

/// <summary>
///     Exercises the local-domain source using hosted records cached from a temporary SQLite
///     database and the same reloadable options binding as the server.
/// </summary>
public sealed class LocalDomainHostNameSourceTests : IAsyncLifetime
{
    private const string Setting = DnsHygieneOptions.SectionName + ":LocalDomain";
    private readonly string _databasePath = Path.Combine(
        Path.GetTempPath(),
        $"ninlil-local-domain-{Guid.NewGuid()}.sqlite3"
    );
    private HostApplicationBuilder _builder;
    private IHost _host;
    private LocalDomainHostNameSource _source;

    /// <inheritdoc />
    public async Task InitializeAsync()
    {
        _builder = Host.CreateApplicationBuilder();
        _builder.Configuration["Storage:ConnectionString"] = $"Data Source={_databasePath}";
        _builder.Configuration[Setting] = "lan";
        _builder.Services.AddNinlilDnsEntityFrameworkCore(_builder.Configuration);
        _builder.Services.Configure<DnsHygieneOptions>(
            _builder.Configuration.GetSection(DnsHygieneOptions.SectionName)
        );
        _builder.Services.AddSingleton<AuthoritativeZoneCache>();
        _builder.Services.AddSingleton(TimeProvider.System);
        _builder.Services.AddSingleton<SecondaryZoneExpiryTracker>();
        _host = _builder.Build();

        await using AsyncServiceScope scope = _host.Services.CreateAsyncScope();
        IServiceProvider services = scope.ServiceProvider;
        await services.GetRequiredService<NinlilDnsContext>().Database.EnsureCreatedAsync();
        IZoneRepository zones = services.GetRequiredService<IZoneRepository>();
        IRecordRepository records = services.GetRequiredService<IRecordRepository>();
        IUnitOfWork unitOfWork = services.GetRequiredService<IUnitOfWork>();

        ZoneEntity lan = new()
        {
            Id = Guid.NewGuid(),
            Name = "lan",
            Type = ZoneTypeEnum.Primary,
        };
        ZoneEntity remote = new()
        {
            Id = Guid.NewGuid(),
            Name = "remote",
            Type = ZoneTypeEnum.Forwarder,
        };
        await zones.AddAsync(lan);
        await zones.AddAsync(remote);
        await unitOfWork.SaveChangesAsync();
        await AddRecordAsync(
            lan,
            "printer.lan",
            DnsResourceRecordTypeEnum.A,
            new ARecordData(IPAddress.Parse("192.168.1.30"))
        );
        await AddRecordAsync(
            lan,
            "printer.lan",
            DnsResourceRecordTypeEnum.RrSig,
            new RrSigRecordData(
                DnsResourceRecordTypeEnum.A,
                DnssecAlgorithmEnum.RsaSha256,
                2,
                180,
                200,
                100,
                1,
                DnsName.Parse("lan"),
                [1]
            )
        );
        await AddRecordAsync(
            lan,
            "alias.lan",
            DnsResourceRecordTypeEnum.Cname,
            new CnameRecordData(DnsName.Parse("printer.lan"))
        );
        await AddRecordAsync(
            lan,
            "child.lan",
            DnsResourceRecordTypeEnum.NS,
            new NsRecordData(DnsName.Parse("child.lan"))
        );
        await AddRecordAsync(
            lan,
            "child.lan",
            DnsResourceRecordTypeEnum.A,
            new ARecordData(IPAddress.Parse("192.168.1.31"))
        );
        await AddRecordAsync(
            remote,
            "printer.remote",
            DnsResourceRecordTypeEnum.A,
            new ARecordData(IPAddress.Parse("192.168.1.32"))
        );
        await unitOfWork.SaveChangesAsync();

        AuthoritativeZoneCache cache = _host.Services.GetRequiredService<AuthoritativeZoneCache>();
        await cache.StartAsync(CancellationToken.None);
        _source = new(
            cache,
            _host.Services.GetRequiredService<IOptionsMonitor<DnsHygieneOptions>>(),
            _host.Services.GetRequiredService<SecondaryZoneExpiryTracker>()
        );

        async Task AddRecordAsync(
            ZoneEntity zone,
            string owner,
            DnsResourceRecordTypeEnum type,
            IDnsRecordData data
        )
        {
            DnsResourceRecord wire = new(
                DnsName.Parse(owner),
                type,
                DnsClassEnum.Internet,
                180,
                DnsRecordDataCodecRegistry.Encode(type, data)
            );
            await records.AddAsync(RecordEntityCodec.FromWireRecord(wire, zone.Id));
        }
    }

    /// <inheritdoc />
    public Task DisposeAsync()
    {
        _host.Dispose();
        TemporaryFiles.DeleteSqliteDatabase(_databasePath);
        return Task.CompletedTask;
    }

    /// <summary>The local-domain source serves a bare owner with the stored address and TTL.</summary>
    [Fact]
    public async Task FindAsync_ForHostedStaticAddress_AnswersUsingBareNameAndStoredTtl()
    {
        LocalHostNameAnswer result = await FindAsync("printer", DnsResourceRecordTypeEnum.A);
        Assert.True(result.Exists);
        Assert.Equal(DnsAnswerSourceEnum.Authoritative, result.AnswerSource);
        DnsResourceRecord address = Assert.Single(result.Records);
        Assert.Equal(DnsName.Parse("printer"), address.Name);
        Assert.Equal(DnsResourceRecordTypeEnum.A, address.Type);
        Assert.Equal(180u, address.TimeToLive);
        Assert.Equal(IPAddress.Parse("192.168.1.30"), new IPAddress(address.Data));
        Assert.Equal(LocalHostNameSourceOrder.LocalDomain, _source.Order);
    }

    /// <summary>A known name with only records of other types returns NODATA.</summary>
    [Fact]
    public async Task FindAsync_ForUnstoredTypeOfKnownHost_ReturnsNoData()
    {
        LocalHostNameAnswer result = await FindAsync("printer", DnsResourceRecordTypeEnum.Aaaa);
        Assert.True(result.Exists);
        Assert.Empty(result.Records);
    }

    /// <summary>A signature for printer.lan cannot authenticate the synthesized owner printer.</summary>
    [Fact]
    public async Task FindAsync_ForQualifiedSignature_ReturnsNoData()
    {
        LocalHostNameAnswer result = await FindAsync("printer", DnsResourceRecordTypeEnum.RrSig);
        Assert.True(result.Exists);
        Assert.Empty(result.Records);
    }

    /// <summary>An alias stays a CNAME and carries no address records for its target.</summary>
    [Fact]
    public async Task FindAsync_ForAlias_ReturnsOnlyTheRenamedCname()
    {
        LocalHostNameAnswer result = await FindAsync("alias", DnsResourceRecordTypeEnum.A);
        Assert.True(result.Exists);
        DnsResourceRecord alias = Assert.Single(result.Records);
        Assert.Equal(DnsName.Parse("alias"), alias.Name);
        Assert.Equal(DnsResourceRecordTypeEnum.Cname, alias.Type);
        CnameRecordData data = Assert.IsType<CnameRecordData>(
            DnsRecordDataCodecRegistry.Decode(alias.Type, alias.Data)
        );
        Assert.Equal(DnsName.Parse("printer.lan"), data.Target);
    }

    /// <summary>Only a domain that the server hosts can supply bare names.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("missing")]
    [InlineData("remote")]
    public async Task FindAsync_ForUnservedDomain_ReturnsNotFound(string domain)
    {
        SetDomain(domain);
        Assert.False(_source.HasHostedZone(domain));
        Assert.False((await FindAsync("printer", DnsResourceRecordTypeEnum.A)).Exists);
    }

    /// <summary>Delegation glue belongs in referrals and must never become a local address answer.</summary>
    [Fact]
    public async Task FindAsync_ForDelegationGlue_ReturnsNotFound()
    {
        Assert.True(_source.HasHostedZone("lan"));
        Assert.False((await FindAsync("child", DnsResourceRecordTypeEnum.A)).Exists);
    }

    /// <summary>Settings changes take effect through the monitor on the same source instance.</summary>
    [Fact]
    public async Task FindAsync_AfterSettingsReload_UsesCurrentDomain()
    {
        SetDomain("");
        Assert.False((await FindAsync("printer", DnsResourceRecordTypeEnum.A)).Exists);
        SetDomain("LAN.");
        Assert.True(_source.HasHostedZone("LAN."));
        Assert.True((await FindAsync("printer", DnsResourceRecordTypeEnum.A)).Exists);
    }

    private void SetDomain(string domain)
    {
        _builder.Configuration[Setting] = domain;
        ((Microsoft.Extensions.Configuration.IConfigurationRoot)_builder.Configuration).Reload();
    }

    private ValueTask<LocalHostNameAnswer> FindAsync(
        string owner,
        DnsResourceRecordTypeEnum type
    ) => _source.FindAsync(DnsName.Parse(owner), type, IPAddress.Loopback, CancellationToken.None);
}
