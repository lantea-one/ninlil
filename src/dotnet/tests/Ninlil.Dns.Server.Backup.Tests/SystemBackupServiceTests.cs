using System.IO.Compression;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Ninlil.Dhcp.Data.Abstractions.Entity;
using Ninlil.Dhcp.Data.Abstractions.Repository;
using Ninlil.Dhcp.Data.EntityFrameworkCore.Extension;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Data.EntityFrameworkCore;
using Ninlil.Dns.Data.EntityFrameworkCore.Extension;
using Ninlil.Dns.Server.Backup.Crypto;
using Ninlil.Dns.Server.Backup.Extension;
using Ninlil.Dns.Server.Backup.Model;
using Ninlil.Dns.Server.Backup.Options;
using Ninlil.Dns.Server.Core.Certificates;

// Define our namespace.
namespace Ninlil.Dns.Server.Backup.Tests;

/// <summary>
///     This class tests <see cref="SystemBackupService" /> against the SQLite-backed EF Core
///     repositories and a Data Protection key ring in a temporary directory, like
///     <c>CaaRecordReconciliationServiceTests</c> and <c>PtrSyncServiceTests</c>. A TSIG secret
///     encrypted with that key ring checks that encrypted fields can still be decrypted after a
///     restore. It also covers the DHCP and client tables, rejected restores, and the
///     encrypted/unencrypted envelope handling. The TLS certificate is not covered.
/// </summary>
[Collection(BackupRestoreCollection.Name)]
public sealed class SystemBackupServiceTests : IAsyncLifetime
{
    private readonly string _databasePath = Path.Combine(
        Path.GetTempPath(),
        $"ninlil-dns-backup-tests-{Guid.NewGuid()}.sqlite3"
    );

    private readonly string _keyRingDirectory = Path.Combine(
        Path.GetTempPath(),
        $"ninlil-dns-backup-tests-keyring-{Guid.NewGuid()}"
    );

    private IHost _host;

    /// <summary>
    ///     Creates an isolated database, configuration and key ring for the backup and restore
    ///     service.
    /// </summary>
    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_keyRingDirectory);

        HostApplicationBuilder builder = Host.CreateApplicationBuilder();
        builder.Configuration["Storage:ConnectionString"] = $"Data Source={_databasePath}";
        builder.Services.AddNinlilDnsEntityFrameworkCore(builder.Configuration);
        builder.Services.AddNinlilDhcpEntityFrameworkCore();
        builder
            .Services.AddDataProtection()
            .SetApplicationName("Ninlil.Dns.Server.Backup.Tests")
            .PersistKeysToFileSystem(new DirectoryInfo(_keyRingDirectory));
        builder.Services.AddSingleton(
            new TlsCertificateOptions
            {
                // Point the certificate at a file that does not exist, so no certificate is
                // backed up or restored in these tests.
                PfxPath = "",
                SelfSignedCertificateStatePath = Path.Combine(
                    _keyRingDirectory,
                    "..",
                    "nonexistent-certificate.pfx"
                ),
            }
        );
        builder.Services.AddSingleton(
            new BackupPathSettings { DataProtectionKeyRingDirectory = _keyRingDirectory }
        );
        builder.Services.AddNinlilDnsServerBackup(builder.Configuration);
        builder.Services.PostConfigure<BackupOptions>(options =>
        {
            options.MinimumPassphraseLength = 8;
        });

        _host = builder.Build();

        await using AsyncServiceScope seedScope = _host.Services.CreateAsyncScope();
        NinlilDnsContext context = seedScope.ServiceProvider.GetRequiredService<NinlilDnsContext>();
        await context.Database.EnsureCreatedAsync();
    }

    /// <summary>
    ///     Disposes the host before removing its temporary files.
    /// </summary>
    public Task DisposeAsync()
    {
        _host.Dispose();

        TemporaryFiles.DeleteSqliteDatabase(_databasePath);

        if (Directory.Exists(_keyRingDirectory))
            Directory.Delete(_keyRingDirectory, recursive: true);

        return Task.CompletedTask;
    }

    /// <summary>
    ///     This method builds an <see cref="IDataProtector" /> on the test key ring directory, as
    ///     <c>TsigSecretProtector</c> does in production, so a test can encrypt a secret and
    ///     decrypt it again after a restore.
    /// </summary>
    private IDataProtector CreateSecretProtector() =>
        DataProtectionProvider
            .Create(new DirectoryInfo(_keyRingDirectory), builder => { })
            .CreateProtector("Ninlil.Dns.Server.Backup.Tests.Secret");

    /// <summary>
    ///     Servers that cannot enforce zone grants must refuse the archive. A supported
    ///     restore must distinguish an empty grant from an unrestricted account.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Restore_ForRestrictedAccount_PreservesZoneAccessInFormatThree(bool empty)
    {
        Guid id = Guid.NewGuid();
        Guid[] zones = empty ? [] : [Guid.NewGuid()];
        await using (AsyncServiceScope scope = _host.Services.CreateAsyncScope())
        {
            UserEntity user = new()
            {
                Id = id,
                UserName = "limited",
                NormalizedUserName = "LIMITED",
            };
            user.SetAllowedZoneIds(zones, 42);
            await scope.ServiceProvider.GetRequiredService<IUserRepository>().AddAsync(user);
            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        }

        IBackupService service = _host.Services.GetRequiredService<IBackupService>();
        byte[] archive = await service.CreateBackupAsync(null);
        using (
            ZipArchive zip = new(
                new MemoryStream(BackupArchiveCodec.Unwrap(archive)),
                ZipArchiveMode.Read
            )
        )
        using (Stream stream = zip.GetEntry("manifest.json").Open())
            Assert.Equal(3, JsonNode.Parse(stream)["FormatVersion"].GetValue<int>());

        await service.RestoreBackupAsync(new MemoryStream(archive), null);
        await using AsyncServiceScope restored = _host.Services.CreateAsyncScope();
        UserEntity account = await restored
            .ServiceProvider.GetRequiredService<IUserRepository>()
            .GetByIdAsync(id);
        Assert.Equal(zones, account.AllowedZoneIds);
        Assert.Equal(42, account.ZoneGrantVersion);
    }

    /// <summary>
    ///     Legacy webhook subscriptions from both legacy formats restore as webhook
    ///     notification channels.
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task Restore_ForAnArchiveWithWebhookSubscriptions_RestoresWebhookChannels(
        int formatVersion
    )
    {
        const string permissionType = "https://ninlil.one/claims/permission";
        Guid roleId = Guid.NewGuid();
        Guid userId = Guid.NewGuid();
        Guid channelId = Guid.NewGuid();

        await using (AsyncServiceScope scope = _host.Services.CreateAsyncScope())
        {
            IRoleRepository roles = scope.ServiceProvider.GetRequiredService<IRoleRepository>();
            IUserRepository users = scope.ServiceProvider.GetRequiredService<IUserRepository>();
            IUnitOfWork unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            await roles.AddAsync(
                new RoleEntity
                {
                    Id = roleId,
                    Name = "legacy-role",
                    NormalizedName = "LEGACY-ROLE",
                }
            );
            await users.AddAsync(
                new UserEntity
                {
                    Id = userId,
                    UserName = "legacy-user",
                    NormalizedUserName = "LEGACY-USER",
                }
            );
            await unitOfWork.SaveChangesAsync();

            await roles.AddClaimAsync(roleId, permissionType, "webhooks:read");
            await roles.AddClaimAsync(roleId, permissionType, "webhookdeliverysettings:write");
            await users.AddClaimsAsync(
                userId,
                [
                    (permissionType, "webhooks:write"),
                    (permissionType, "webhookdeliverysettings:read"),
                    ("fixture-metadata", "webhooks:read"),
                ]
            );
            await unitOfWork.SaveChangesAsync();
        }

        IBackupService backupService = _host.Services.GetRequiredService<IBackupService>();
        byte[] archive = await backupService.CreateBackupAsync(null);
        using MemoryStream legacyZip = new();
        legacyZip.Write(BackupArchiveCodec.Unwrap(archive));
        using (ZipArchive zip = new(legacyZip, ZipArchiveMode.Update, leaveOpen: true))
        {
            ZipArchiveEntry manifestEntry = zip.GetEntry("manifest.json");
            JsonObject manifest;
            using (Stream stream = manifestEntry.Open())
                manifest = JsonNode.Parse(stream).AsObject();

            JsonObject counts = manifest["EntityCounts"].AsObject();
            counts.Remove("NotificationChannels");
            counts["WebhookSubscriptions"] = 1;
            zip.GetEntry("database/NotificationChannels.json").Delete();

            ZipArchiveEntry accounts = zip.GetEntry("database/Users.json");
            JsonArray rows;
            using (Stream stream = accounts.Open())
                rows = JsonNode.Parse(stream).AsArray();
            foreach (JsonNode row in rows)
            {
                row.AsObject().Remove("AllowedZoneIds");
                row.AsObject().Remove("ZoneGrantVersion");
            }
            accounts.Delete();
            using (StreamWriter writer = new(zip.CreateEntry("database/Users.json").Open()))
                writer.Write(rows.ToJsonString());

            manifest["FormatVersion"] = formatVersion;
            if (formatVersion == 1)
            {
                counts.Remove("DnsNameOwners");
                zip.GetEntry("database/DnsNameOwners.json").Delete();
            }

            manifestEntry.Delete();
            using (StreamWriter writer = new(zip.CreateEntry("manifest.json").Open()))
                writer.Write(manifest.ToJsonString());

            using (
                StreamWriter writer = new(
                    zip.CreateEntry("database/WebhookSubscriptions.json").Open()
                )
            )
                writer.Write(
                    $$"""
                    [{
                        "Id": "{{channelId}}",
                        "Name": "legacy-channel",
                        "TargetUrl": "https://example.com/hook",
                        "EventTypeNames": ["DnsZoneChanged"],
                        "AuthMode": "bearer",
                        "AuthCredentialsEncrypted": "fixture-credential",
                        "HmacSigningSecretEncrypted": "fixture-signing-secret",
                        "MaxDeliveryAttempts": 4,
                        "IsDisabled": true
                    }]
                    """
                );
        }

        using MemoryStream legacyArchive = new(BackupArchiveCodec.Wrap(legacyZip.ToArray()));
        BackupRestoreSummary summary = null;
        Exception restoreError = await Record.ExceptionAsync(async () =>
        {
            summary = await backupService.RestoreBackupAsync(legacyArchive, null);
        });
        Assert.Null(restoreError);
        Assert.Equal(1, summary.EntityCounts["NotificationChannels"]);

        await using AsyncServiceScope verifyScope = _host.Services.CreateAsyncScope();
        UserEntity account = await verifyScope
            .ServiceProvider.GetRequiredService<IUserRepository>()
            .GetByIdAsync(userId);
        Assert.Null(account.AllowedZoneIds);
        Assert.Equal(0, account.ZoneGrantVersion);
        NotificationChannelEntity channel = await verifyScope
            .ServiceProvider.GetRequiredService<INotificationChannelRepository>()
            .GetByIdAsync(channelId);
        Assert.NotNull(channel);
        Assert.Equal(NotificationChannelKindEnum.Webhook, channel.Kind);
        Assert.Equal("https://example.com/hook", channel.TargetUrl);
        Assert.Equal(["DnsZoneChanged"], channel.EventTypeNames);
        Assert.Equal(WebhookAuthModeEnum.Bearer, channel.AuthMode);
        Assert.Equal("fixture-credential", channel.AuthCredentialsEncrypted);
        Assert.Equal("fixture-signing-secret", channel.HmacSigningSecretEncrypted);
        Assert.Equal(4, channel.MaxDeliveryAttempts);
        Assert.True(channel.IsDisabled);

        IReadOnlyList<RoleClaimEntity> roleClaims = await verifyScope
            .ServiceProvider.GetRequiredService<IRoleRepository>()
            .ListClaimsAsync(roleId);
        Assert.Equal(
            ["notificationdeliverysettings:write", "notifications:read"],
            roleClaims
                .Where(claim => claim.ClaimType == permissionType)
                .Select(claim => claim.ClaimValue)
                .Order()
        );

        IReadOnlyList<UserClaimEntity> userClaims = await verifyScope
            .ServiceProvider.GetRequiredService<IUserRepository>()
            .ListClaimsAsync(userId);
        Assert.Equal(
            ["notificationdeliverysettings:read", "notifications:write"],
            userClaims
                .Where(claim => claim.ClaimType == permissionType)
                .Select(claim => claim.ClaimValue)
                .Order()
        );
        Assert.Contains(
            userClaims,
            claim => claim.ClaimType == "fixture-metadata" && claim.ClaimValue == "webhooks:read"
        );
    }

    /// <summary>
    ///     A complete export and restore preserves the fixture rows and keeps protected
    ///     application data readable.
    /// </summary>
    [Fact]
    public async Task ARoundTripPreservesEveryEntityAndKeepsAnEncryptedSecretDecryptable()
    {
        IServiceScopeFactory scopeFactory =
            _host.Services.GetRequiredService<IServiceScopeFactory>();

        // Seed a zone with a record, a TSIG key whose secret is encrypted with the test key
        // ring, a notification channel, and both kinds of identity claim.
        Guid zoneId = Guid.NewGuid();
        Guid recordId = Guid.NewGuid();
        Guid ownerId = Guid.NewGuid();
        DateTimeOffset claimedAt = DateTimeOffset.FromUnixTimeSeconds(1750000000);
        DateTimeOffset refreshedAt = claimedAt.AddHours(1).AddTicks(7);
        Guid tsigKeyId = Guid.NewGuid();
        Guid channelId = Guid.NewGuid();
        Guid roleId = Guid.NewGuid();
        Guid userId = Guid.NewGuid();

        const string plaintextSecret = "this-is-a-real-tsig-shared-secret";
        string encryptedSecret = CreateSecretProtector().Protect(plaintextSecret);

        await using (AsyncServiceScope seedScope = scopeFactory.CreateAsyncScope())
        {
            IZoneRepository zoneRepository =
                seedScope.ServiceProvider.GetRequiredService<IZoneRepository>();
            IRecordRepository recordRepository =
                seedScope.ServiceProvider.GetRequiredService<IRecordRepository>();
            ITsigKeyRepository tsigKeyRepository =
                seedScope.ServiceProvider.GetRequiredService<ITsigKeyRepository>();
            IRoleRepository roleRepository =
                seedScope.ServiceProvider.GetRequiredService<IRoleRepository>();
            IUserRepository userRepository =
                seedScope.ServiceProvider.GetRequiredService<IUserRepository>();
            IUnitOfWork unitOfWork = seedScope.ServiceProvider.GetRequiredService<IUnitOfWork>();

            await zoneRepository.AddAsync(
                new ZoneEntity
                {
                    Id = zoneId,
                    Name = "backup-round-trip.example",
                    Type = ZoneTypeEnum.Primary,
                    GssUpdateEnabled = true,
                    AgingEnabled = true,
                    AgingNoRefreshInterval = TimeSpan.FromDays(3),
                    AgingRefreshInterval = TimeSpan.FromDays(9),
                    GssUpdatePrincipals = ["*@EXAMPLE.TEST"],
                    GssUpdateProxyPrincipals = ["dhcp@EXAMPLE.TEST"],
                    UnsignedUpdateNetworks = ["192.0.2.0/24"],
                    CreatedAtUtc = DateTimeOffset.UtcNow,
                }
            );
            await recordRepository.AddAsync(
                new RecordEntity
                {
                    Id = recordId,
                    DynamicRefreshedUtc = refreshedAt,
                    ZoneId = zoneId,
                    Name = "backup-round-trip.example",
                    Type = DnsResourceRecordTypeEnum.A,
                    TimeToLiveSeconds = 3600,
                    DataJson = """{"Address":"203.0.113.9"}""",
                    CreatedAtUtc = DateTimeOffset.UtcNow,
                }
            );
            await seedScope
                .ServiceProvider.GetRequiredService<IDnsNameOwnerRepository>()
                .SetAsync(
                    new DnsNameOwnerEntity
                    {
                        Id = ownerId,
                        ZoneId = zoneId,
                        Name = "backup-round-trip.example",
                        Principal = "host@EXAMPLE.TEST",
                        CreatedAtUtc = claimedAt,
                    }
                );
            await tsigKeyRepository.AddAsync(
                new TsigKeyEntity
                {
                    Id = tsigKeyId,
                    Name = "backup-round-trip-key",
                    AlgorithmName = "hmac-sha256.",
                    SecretEncrypted = encryptedSecret,
                    CreatedAtUtc = DateTimeOffset.UtcNow,
                }
            );
            await seedScope
                .ServiceProvider.GetRequiredService<INotificationChannelRepository>()
                .AddAsync(
                    new NotificationChannelEntity
                    {
                        Id = channelId,
                        Name = "backup-round-trip-channel",
                        Kind = NotificationChannelKindEnum.Email,
                        EmailRecipients = ["backup@example.com", "admin@example.com"],
                        EmailSubjectTemplate = "Backup result",
                    }
                );
            await roleRepository.AddAsync(
                new RoleEntity
                {
                    Id = roleId,
                    Name = "backup-round-trip-role",
                    NormalizedName = "BACKUP-ROUND-TRIP-ROLE",
                    CreatedAtUtc = DateTimeOffset.UtcNow,
                }
            );
            await userRepository.AddAsync(
                new UserEntity
                {
                    Id = userId,
                    UserName = "backup-round-trip-user",
                    NormalizedUserName = "BACKUP-ROUND-TRIP-USER",
                    PasswordHash = "not-a-real-hash",
                    CreatedAtUtc = DateTimeOffset.UtcNow,
                }
            );
            await unitOfWork.SaveChangesAsync();

            await roleRepository.AddClaimAsync(roleId, "Permission", "zones:read");
            await userRepository.AddToRoleAsync(userId, roleId);
            await userRepository.AddClaimsAsync(userId, [("Permission", "notifications:read")]);
            await unitOfWork.SaveChangesAsync();
        }

        // Check the secret decrypts before the backup, so a later failure points at the restore.
        Assert.Equal(plaintextSecret, CreateSecretProtector().Unprotect(encryptedSecret));

        IBackupService backupService = _host.Services.GetRequiredService<IBackupService>();
        byte[] archive = await backupService.CreateBackupAsync("a-strong-test-passphrase");

        // Remove the seeded records, zones and TSIG keys and delete the key ring files, like a
        // new installation the archive is restored onto.
        await using (AsyncServiceScope wipeScope = scopeFactory.CreateAsyncScope())
        {
            IUnitOfWork unitOfWork = wipeScope.ServiceProvider.GetRequiredService<IUnitOfWork>();

            foreach (
                RecordEntity record in await wipeScope
                    .ServiceProvider.GetRequiredService<IRecordRepository>()
                    .ListAsync()
            )
                wipeScope.ServiceProvider.GetRequiredService<IRecordRepository>().Remove(record);

            foreach (
                ZoneEntity zone in await wipeScope
                    .ServiceProvider.GetRequiredService<IZoneRepository>()
                    .ListAsync()
            )
                wipeScope.ServiceProvider.GetRequiredService<IZoneRepository>().Remove(zone);

            foreach (
                TsigKeyEntity key in await wipeScope
                    .ServiceProvider.GetRequiredService<ITsigKeyRepository>()
                    .ListAsync()
            )
                wipeScope.ServiceProvider.GetRequiredService<ITsigKeyRepository>().Remove(key);

            await unitOfWork.SaveChangesAsync();
        }

        foreach (string keyFile in Directory.GetFiles(_keyRingDirectory, "key-*.xml"))
            File.Delete(keyFile);

        Assert.Empty(await _host.Services.GetRequiredService<IZoneRepository>().ListAsync());

        BackupRestoreSummary summary = await backupService.RestoreBackupAsync(
            new MemoryStream(archive),
            "a-strong-test-passphrase"
        );

        Assert.True(summary.TotalEntitiesImported > 0);
        Assert.Equal(1, summary.EntityCounts["Zones"]);
        Assert.Equal(1, summary.EntityCounts["Records"]);
        Assert.Equal(1, summary.EntityCounts["DnsNameOwners"]);
        Assert.Equal(1, summary.EntityCounts["TsigKeys"]);
        Assert.Equal(1, summary.EntityCounts["NotificationChannels"]);
        Assert.Equal(1, summary.EntityCounts["Roles"]);
        Assert.Equal(1, summary.EntityCounts["Users"]);

        await using AsyncServiceScope verifyScope = scopeFactory.CreateAsyncScope();

        ZoneEntity restoredZone = await verifyScope
            .ServiceProvider.GetRequiredService<IZoneRepository>()
            .GetByIdAsync(zoneId);
        Assert.NotNull(restoredZone);
        Assert.Equal("backup-round-trip.example", restoredZone.Name);
        Assert.True(restoredZone.GssUpdateEnabled);
        Assert.True(restoredZone.AgingEnabled);
        Assert.Equal(TimeSpan.FromDays(3), restoredZone.AgingNoRefreshInterval);
        Assert.Equal(TimeSpan.FromDays(9), restoredZone.AgingRefreshInterval);
        Assert.Equal(["*@EXAMPLE.TEST"], restoredZone.GssUpdatePrincipals);
        Assert.Equal(["dhcp@EXAMPLE.TEST"], restoredZone.GssUpdateProxyPrincipals);
        Assert.Equal(["192.0.2.0/24"], restoredZone.UnsignedUpdateNetworks);

        DnsNameOwnerEntity restoredOwner = await verifyScope
            .ServiceProvider.GetRequiredService<IDnsNameOwnerRepository>()
            .GetAsync(zoneId, restoredZone.Name);
        Assert.NotNull(restoredOwner);
        Assert.Equal(ownerId, restoredOwner.Id);
        Assert.Equal("host@EXAMPLE.TEST", restoredOwner.Principal);
        Assert.Equal(claimedAt, restoredOwner.CreatedAtUtc);

        RecordEntity restoredRecord = await verifyScope
            .ServiceProvider.GetRequiredService<IRecordRepository>()
            .GetByIdAsync(recordId);
        Assert.NotNull(restoredRecord);
        Assert.Equal(zoneId, restoredRecord.ZoneId);
        Assert.Equal(refreshedAt, restoredRecord.DynamicRefreshedUtc);

        TsigKeyEntity restoredKey = await verifyScope
            .ServiceProvider.GetRequiredService<ITsigKeyRepository>()
            .GetByIdAsync(tsigKeyId);
        Assert.NotNull(restoredKey);

        // The key assertion: the ciphertext came back unchanged, and a new IDataProtector on the
        // key ring the restore wrote can decrypt it.
        Assert.Equal(encryptedSecret, restoredKey.SecretEncrypted);
        Assert.Equal(
            plaintextSecret,
            CreateSecretProtector().Unprotect(restoredKey.SecretEncrypted)
        );

        NotificationChannelEntity restoredChannel = await verifyScope
            .ServiceProvider.GetRequiredService<INotificationChannelRepository>()
            .GetByIdAsync(channelId);
        Assert.NotNull(restoredChannel);
        Assert.Equal(NotificationChannelKindEnum.Email, restoredChannel.Kind);
        Assert.Equal(["backup@example.com", "admin@example.com"], restoredChannel.EmailRecipients);
        Assert.Equal("Backup result", restoredChannel.EmailSubjectTemplate);

        // The identity relationships, which the catalog does not cover, must also be back on
        // the same user and role identifiers.
        IUserRepository verifyUserRepository =
            verifyScope.ServiceProvider.GetRequiredService<IUserRepository>();
        IRoleRepository verifyRoleRepository =
            verifyScope.ServiceProvider.GetRequiredService<IRoleRepository>();

        IReadOnlyList<RoleEntity> restoredUserRoles = await verifyUserRepository.ListRolesAsync(
            userId
        );
        Assert.Single(restoredUserRoles);
        Assert.Equal(roleId, restoredUserRoles[0].Id);

        IReadOnlyList<UserClaimEntity> restoredUserClaims =
            await verifyUserRepository.ListClaimsAsync(userId);
        Assert.Contains(
            restoredUserClaims,
            claim => claim.ClaimType == "Permission" && claim.ClaimValue == "notifications:read"
        );

        IReadOnlyList<RoleClaimEntity> restoredRoleClaims =
            await verifyRoleRepository.ListClaimsAsync(roleId);
        Assert.Contains(
            restoredRoleClaims,
            claim => claim.ClaimType == "Permission" && claim.ClaimValue == "zones:read"
        );
    }

    /// <summary>
    ///     This test checks that the client registry, access-control rules, cluster peers and every
    ///     DHCP table survive a backup and restore, which a storage-engine switch relies on. Every
    ///     seeded row is removed after the backup, so each one found afterwards came from the
    ///     archive.
    /// </summary>
    [Fact]
    public async Task ARoundTripPreservesClientRegistryAccessControlClusterAndDhcpData()
    {
        IServiceScopeFactory scopeFactory =
            _host.Services.GetRequiredService<IServiceScopeFactory>();
        DateTimeOffset now = DateTimeOffset.UtcNow;

        DnsClientEntity device = new()
        {
            Id = Guid.NewGuid(),
            DisplayName = "living-room-tv",
            CreatedAtUtc = now,
        };
        DnsClientAddressEntity address = new()
        {
            Id = Guid.NewGuid(),
            ClientId = device.Id,
            ClientIdentifier = "aa:bb:cc:dd:ee:ff",
            ProtocolVersion = InternetProtocolVersionEnum.IPv4,
            FirstSeenUtc = now,
            CreatedAtUtc = now,
        };
        DnsClientScheduleEntity schedule = new()
        {
            Id = Guid.NewGuid(),
            ClientId = device.Id,
            DaysOfWeek = DnsScheduleDayOfWeekEnum.Monday,
            StartTime = new TimeOnly(22, 0),
            EndTime = new TimeOnly(6, 0),
            TimeZoneId = "UTC",
            CreatedAtUtc = now,
        };
        DnsClientStaticAddressMappingEntity mapping = new()
        {
            Id = Guid.NewGuid(),
            Cidr = "192.0.2.10",
            ClientIdentifier = "aa:bb:cc:dd:ee:ff",
            ProtocolVersion = InternetProtocolVersionEnum.IPv4,
            CreatedAtUtc = now,
        };
        DnsAccessControlRuleEntity rule = new()
        {
            Id = Guid.NewGuid(),
            Name = "lan",
            Cidr = "192.0.2.0/24",
            CreatedAtUtc = now,
        };
        ClusterNodeEntity peer = new()
        {
            Id = Guid.NewGuid(),
            Name = "ninlil-basement",
            RemoteNodeId = Guid.NewGuid(),
            Host = "192.0.2.53",
            Port = 443,
            TsigKeyName = "cluster-key",
            TlsCertificateThumbprint = "00",
            CreatedAtUtc = now,
        };
        DhcpScopeEntity scope = new()
        {
            Id = Guid.NewGuid(),
            Name = "lan",
            ProtocolVersion = InternetProtocolVersionEnum.IPv4,
            RangeStartAddress = "192.0.2.100",
            RangeEndAddress = "192.0.2.200",
            ExcludedRanges = ["192.0.2.102", "192.0.2.110-192.0.2.119"],
            KnownClientsOnly = true,
            SubnetPrefixLength = 24,
            CreatedAtUtc = now,
        };
        DhcpReservationEntity reservation = new()
        {
            Id = Guid.NewGuid(),
            ScopeId = scope.Id,
            ClientIdentifier = "aa:bb:cc:dd:ee:ff",
            IpAddress = "192.0.2.150",
            CreatedAtUtc = now,
        };
        DhcpScopeCustomOptionEntity customOption = new()
        {
            Id = Guid.NewGuid(),
            ScopeId = scope.Id,
            OptionTag = 42,
            ValueHex = "c0000201",
            CreatedAtUtc = now,
        };
        LeaseEntity lease = new()
        {
            Id = Guid.NewGuid(),
            ProtocolVersion = InternetProtocolVersionEnum.IPv4,
            ScopeId = scope.Id,
            ScopeName = "lan",
            ClientIdentifier = "11:22:33:44:55:66",
            IpAddress = "192.0.2.101",
            State = LeaseStateEnum.Active,
            LeaseExpiresAtUtc = now.AddHours(1),
            CreatedAtUtc = now,
        };

        await using (AsyncServiceScope seedScope = scopeFactory.CreateAsyncScope())
        {
            IServiceProvider services = seedScope.ServiceProvider;
            await services.GetRequiredService<IDnsClientRepository>().AddAsync(device);
            await services.GetRequiredService<IDnsClientAddressRepository>().AddAsync(address);
            await services.GetRequiredService<IDnsClientScheduleRepository>().AddAsync(schedule);
            await services
                .GetRequiredService<IDnsClientStaticAddressMappingRepository>()
                .AddAsync(mapping);
            await services.GetRequiredService<IDnsAccessControlRuleRepository>().AddAsync(rule);
            await services.GetRequiredService<IClusterNodeRepository>().AddAsync(peer);
            await services.GetRequiredService<IDhcpScopeRepository>().AddAsync(scope);
            await services.GetRequiredService<IDhcpReservationRepository>().AddAsync(reservation);
            await services
                .GetRequiredService<IDhcpScopeCustomOptionRepository>()
                .AddAsync(customOption);
            await services.GetRequiredService<ILeaseRepository>().AddAsync(lease);
            await services.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        }

        IBackupService backupService = _host.Services.GetRequiredService<IBackupService>();
        byte[] archive = await backupService.CreateBackupAsync("a-strong-test-passphrase");

        // Remove every seeded row, children before parents, so the restore must bring each back.
        await using (AsyncServiceScope wipeScope = scopeFactory.CreateAsyncScope())
        {
            IServiceProvider services = wipeScope.ServiceProvider;
            await RemoveAsync(services.GetRequiredService<ILeaseRepository>(), lease.Id);
            await RemoveAsync(
                services.GetRequiredService<IDhcpScopeCustomOptionRepository>(),
                customOption.Id
            );
            await RemoveAsync(
                services.GetRequiredService<IDhcpReservationRepository>(),
                reservation.Id
            );
            await RemoveAsync(services.GetRequiredService<IDhcpScopeRepository>(), scope.Id);
            await RemoveAsync(services.GetRequiredService<IClusterNodeRepository>(), peer.Id);
            await RemoveAsync(
                services.GetRequiredService<IDnsAccessControlRuleRepository>(),
                rule.Id
            );
            await RemoveAsync(
                services.GetRequiredService<IDnsClientStaticAddressMappingRepository>(),
                mapping.Id
            );
            await RemoveAsync(
                services.GetRequiredService<IDnsClientScheduleRepository>(),
                schedule.Id
            );
            await RemoveAsync(
                services.GetRequiredService<IDnsClientAddressRepository>(),
                address.Id
            );
            await RemoveAsync(services.GetRequiredService<IDnsClientRepository>(), device.Id);
            await services.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        }

        BackupRestoreSummary summary = await backupService.RestoreBackupAsync(
            new MemoryStream(archive),
            "a-strong-test-passphrase"
        );

        // Every catalog entry must be reported, whether or not it held any rows.
        foreach (Catalog.BackupEntityDescriptor descriptor in Catalog.BackupEntityCatalog.Entries)
            Assert.True(summary.EntityCounts.ContainsKey(descriptor.Name), descriptor.Name);

        await using AsyncServiceScope verifyScope = scopeFactory.CreateAsyncScope();
        IServiceProvider verify = verifyScope.ServiceProvider;

        // The device must still resolve to its identifier through its restored address.
        DnsClientEntity restoredDevice = await verify
            .GetRequiredService<IDnsClientRepository>()
            .GetByClientIdentifierAsync("aa:bb:cc:dd:ee:ff", InternetProtocolVersionEnum.IPv4);
        Assert.Equal(device.Id, restoredDevice?.Id);
        Assert.Equal("living-room-tv", restoredDevice.DisplayName);

        Assert.NotNull(
            await verify
                .GetRequiredService<IDnsClientScheduleRepository>()
                .GetByIdAsync(schedule.Id)
        );
        Assert.NotNull(
            await verify
                .GetRequiredService<IDnsClientStaticAddressMappingRepository>()
                .GetByIdAsync(mapping.Id)
        );
        Assert.NotNull(
            await verify.GetRequiredService<IDnsAccessControlRuleRepository>().GetByIdAsync(rule.Id)
        );
        Assert.NotNull(
            await verify.GetRequiredService<IClusterNodeRepository>().GetByIdAsync(peer.Id)
        );
        DhcpScopeEntity restoredScope = await verify
            .GetRequiredService<IDhcpScopeRepository>()
            .GetByIdAsync(scope.Id);
        Assert.True(restoredScope.KnownClientsOnly);
        Assert.Equal(scope.ExcludedRanges, restoredScope.ExcludedRanges);
        Assert.Equal(
            scope.Id,
            (
                await verify
                    .GetRequiredService<IDhcpReservationRepository>()
                    .GetByIdAsync(reservation.Id)
            )?.ScopeId
        );
        Assert.Equal(
            "c0000201",
            (
                await verify
                    .GetRequiredService<IDhcpScopeCustomOptionRepository>()
                    .GetByIdAsync(customOption.Id)
            )?.ValueHex
        );
        LeaseEntity restoredLease = await verify
            .GetRequiredService<ILeaseRepository>()
            .GetByIdAsync(lease.Id);
        Assert.Equal("192.0.2.101", restoredLease?.IpAddress);
        Assert.Equal(LeaseStateEnum.Active, restoredLease.State);
    }

    private static async Task RemoveAsync<TEntity>(IRepository<TEntity> repository, Guid id)
        where TEntity : EntityBase => repository.Remove(await repository.GetByIdAsync(id));

    /// <summary>
    ///     An incorrect passphrase prevents restore and leaves the existing zone intact.
    /// </summary>
    [Fact]
    public async Task RestoreWithTheWrongPassphraseThrowsAndLeavesTheDatabaseUntouched()
    {
        await SeedOneZoneAsync();

        IBackupService backupService = _host.Services.GetRequiredService<IBackupService>();
        byte[] archive = await backupService.CreateBackupAsync("the-real-passphrase-12345");

        await Assert.ThrowsAsync<BackupDecryptionFailedException>(() =>
            backupService.RestoreBackupAsync(
                new MemoryStream(archive),
                "a-completely-wrong-passphrase"
            )
        );

        // Nothing was written: the one seeded zone is still the only zone.
        Assert.Single(await _host.Services.GetRequiredService<IZoneRepository>().ListAsync());
    }

    /// <summary>
    ///     The archive fails validation after modification and the existing zone survives.
    /// </summary>
    [Fact]
    public async Task RestoreWithATamperedArchiveThrowsAndLeavesTheDatabaseUntouched()
    {
        await SeedOneZoneAsync();

        IBackupService backupService = _host.Services.GetRequiredService<IBackupService>();
        byte[] archive = await backupService.CreateBackupAsync("a-strong-test-passphrase");

        // Corrupt one byte inside the ciphertext.
        archive[archive.Length / 2] ^= 0xFF;

        await Assert.ThrowsAsync<BackupDecryptionFailedException>(() =>
            backupService.RestoreBackupAsync(new MemoryStream(archive), "a-strong-test-passphrase")
        );

        Assert.Single(await _host.Services.GetRequiredService<IZoneRepository>().ListAsync());
    }

    /// <summary>
    ///     A supplied passphrase must meet the minimum length before an encrypted backup is
    ///     created.
    /// </summary>
    [Fact]
    public async Task CreateBackupWithATooShortPassphraseThrowsArgumentException()
    {
        IBackupService backupService = _host.Services.GetRequiredService<IBackupService>();

        await Assert.ThrowsAsync<ArgumentException>(() => backupService.CreateBackupAsync("short"));
    }

    /// <summary>
    ///     A whitespace-only passphrase cannot request either an encrypted export or the
    ///     unencrypted default.
    /// </summary>
    [Theory]
    [InlineData(" ")]
    [InlineData("            ")]
    [InlineData("\t \n")]
    public async Task CreateBackupWithAWhitespaceOnlyPassphraseThrowsArgumentException(
        string passphrase
    )
    {
        IBackupService backupService = _host.Services.GetRequiredService<IBackupService>();

        ArgumentException exception = await Assert.ThrowsAsync<ArgumentException>(() =>
            backupService.CreateBackupAsync(passphrase)
        );

        Assert.Contains("only spaces", exception.Message);
    }

    /// <summary>
    ///     An explicitly empty passphrase selects the unencrypted format.
    /// </summary>
    [Fact]
    public async Task CreateBackupWithAnEmptyPassphraseProducesAnUnencryptedArchive()
    {
        IBackupService backupService = _host.Services.GetRequiredService<IBackupService>();

        byte[] archive = await backupService.CreateBackupAsync("");

        Assert.Equal(BackupArchiveKind.Unencrypted, BackupArchiveCodec.PeekKind(archive));
    }

    /// <summary>
    ///     An archive produced without a passphrase can restore its rows without a passphrase.
    /// </summary>
    [Fact]
    public async Task CreateBackupWithNoPassphraseProducesAnUnencryptedArchiveThatRestoresWithoutOne()
    {
        await SeedOneZoneAsync();

        IBackupService backupService = _host.Services.GetRequiredService<IBackupService>();
        byte[] archive = await backupService.CreateBackupAsync(null);

        Assert.Equal(BackupArchiveKind.Unencrypted, BackupArchiveCodec.PeekKind(archive));

        BackupRestoreSummary summary = await backupService.RestoreBackupAsync(
            new MemoryStream(archive),
            null
        );

        Assert.True(summary.TotalEntitiesImported > 0);
        Assert.Equal(1, summary.EntityCounts["Zones"]);
    }

    /// <summary>
    ///     A data-only restore imports rows while leaving the target configuration and key
    ///     directory untouched.
    /// </summary>
    [Fact]
    public async Task RestoreWithRestoreFilesFalse_LeavesTheConfigurationFileAndKeyRingUntouched()
    {
        await SeedOneZoneAsync();

        // Writing into the path settings singleton points the service at a configuration file
        // for this test only; the host is private to this test instance.
        string configurationPath = Path.Combine(_keyRingDirectory, "runtime-settings.json");
        _host.Services.GetRequiredService<BackupPathSettings>().RuntimeConfigurationFilePath =
            configurationPath;
        await File.WriteAllTextAsync(configurationPath, "{\"Storage\":{\"Engine\":\"Sqlite\"}}");
        CreateSecretProtector().Protect("make sure a key ring file exists");

        IBackupService backupService = _host.Services.GetRequiredService<IBackupService>();
        byte[] archive = await backupService.CreateBackupAsync(null);

        // After the backup the file changes and a key ring file disappears.
        const string changedConfiguration = "{\"Storage\":{\"Engine\":\"PostgreSql\"}}";
        await File.WriteAllTextAsync(configurationPath, changedConfiguration);
        string[] keyFilesBefore = Directory.GetFiles(_keyRingDirectory, "key-*.xml");
        Assert.NotEmpty(keyFilesBefore);
        foreach (string keyFile in keyFilesBefore)
            File.Delete(keyFile);

        BackupRestoreSummary summary = await backupService.RestoreBackupAsync(
            new MemoryStream(archive),
            null,
            restoreFiles: false
        );

        Assert.Equal(1, summary.EntityCounts["Zones"]);
        Assert.Equal(changedConfiguration, await File.ReadAllTextAsync(configurationPath));
        Assert.Empty(Directory.GetFiles(_keyRingDirectory, "key-*.xml"));

        // The default restores the files again, which proves the test would notice a leak.
        await backupService.RestoreBackupAsync(new MemoryStream(archive), null);
        Assert.Contains("\"Sqlite\"", await File.ReadAllTextAsync(configurationPath));
        Assert.NotEmpty(Directory.GetFiles(_keyRingDirectory, "key-*.xml"));
    }

    /// <summary>
    ///     Unencrypted archive detection controls restore even when the caller supplies a
    ///     passphrase.
    /// </summary>
    [Fact]
    public async Task RestoringAnUnencryptedArchiveIgnoresAStrayPassphraseInstead()
    {
        await SeedOneZoneAsync();

        IBackupService backupService = _host.Services.GetRequiredService<IBackupService>();
        byte[] archive = await backupService.CreateBackupAsync("");

        // A passphrase given for an unencrypted archive (by its header) is ignored and must not
        // make the restore fail.
        BackupRestoreSummary summary = await backupService.RestoreBackupAsync(
            new MemoryStream(archive),
            "a-passphrase-nobody-asked-for"
        );

        Assert.True(summary.TotalEntitiesImported > 0);
    }

    /// <summary>
    ///     Missing required credentials prevent an encrypted restore from changing stored rows.
    /// </summary>
    [Fact]
    public async Task RestoringAnEncryptedArchiveWithNoPassphraseThrowsArgumentExceptionAndLeavesDataUntouched()
    {
        await SeedOneZoneAsync();

        IBackupService backupService = _host.Services.GetRequiredService<IBackupService>();
        byte[] archive = await backupService.CreateBackupAsync("a-strong-test-passphrase");

        await Assert.ThrowsAsync<ArgumentException>(() =>
            backupService.RestoreBackupAsync(new MemoryStream(archive), null)
        );

        Assert.Single(await _host.Services.GetRequiredService<IZoneRepository>().ListAsync());
    }

    /// <summary>
    ///     Successfully decoded bytes still need to be a readable ZIP before import begins.
    /// </summary>
    [Fact]
    public async Task RestoreRejectsAnArchiveThatIsNotAValidZipOnceDecrypted()
    {
        byte[] notAZipInside = Crypto.BackupArchiveCodec.Encrypt(
            [1, 2, 3, 4, 5],
            "a-strong-test-passphrase"
        );

        IBackupService backupService = _host.Services.GetRequiredService<IBackupService>();

        await Assert.ThrowsAsync<BackupArchiveInvalidException>(() =>
            backupService.RestoreBackupAsync(
                new MemoryStream(notAZipInside),
                "a-strong-test-passphrase"
            )
        );
    }

    private async Task SeedOneZoneAsync()
    {
        await using AsyncServiceScope seedScope = _host
            .Services.GetRequiredService<IServiceScopeFactory>()
            .CreateAsyncScope();
        IZoneRepository zoneRepository =
            seedScope.ServiceProvider.GetRequiredService<IZoneRepository>();
        IUnitOfWork unitOfWork = seedScope.ServiceProvider.GetRequiredService<IUnitOfWork>();

        await zoneRepository.AddAsync(
            new ZoneEntity
            {
                Id = Guid.NewGuid(),
                Name = "seed-only.example",
                Type = ZoneTypeEnum.Primary,
                CreatedAtUtc = DateTimeOffset.UtcNow,
            }
        );
        await unitOfWork.SaveChangesAsync();
    }
}
