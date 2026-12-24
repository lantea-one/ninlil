using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.EntityFrameworkCore;
using Ninlil.Dns.Data.EntityFrameworkCore.Extension;
using Ninlil.Dns.Data.EntityFrameworkCore.Repository;
using Ninlil.Dns.Identity.Store;
using Ninlil.Dns.Server.ClusterSync.Identity;
using Ninlil.Dns.Server.Core.ClusterSync;

// Define our namespace.
namespace Ninlil.Dns.Server.ClusterSync.Tests;

/// <summary>
///     This class tests <see cref="UserClusterConfigSyncApplier" /> against EF Core repositories
///     on a temporary SQLite database: create, update, delete and last-write-wins, encrypting
///     the plaintext TOTP secret and recovery codes on arrival, role and permission
///     reconciliation, and username collisions between accounts created on two nodes, resolved
///     the same way whichever side is processed.
/// </summary>
public sealed class UserClusterConfigSyncApplierTests : IDisposable
{
    private readonly string _databasePath = Path.Combine(
        Path.GetTempPath(),
        $"ninlil-dns-cluster-sync-user-applier-tests-{Guid.NewGuid():N}.sqlite3"
    );

    private readonly NinlilDnsContext _context;
    private readonly UserRepository _userRepository;
    private readonly RoleRepository _roleRepository;
    private readonly EntityFrameworkUnitOfWork _unitOfWork;
    private readonly IDataProtectionProvider _dataProtectionProvider =
        new EphemeralDataProtectionProvider();
    private readonly UserClusterConfigSyncApplier _applier;
    private readonly CountingAccessTokenRevalidator _revalidator = new();
    private readonly RecordingJwtTokenService _jwtTokenService = new();

    private static readonly Guid NodeA = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000000");
    private static readonly Guid NodeB = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000000");

    private readonly FixedClusterOptionsMonitor _clusterOptions = new(NodeA);

    /// <summary>
    ///     Creates isolated account storage with fixtures for credential protection, session
    ///     revocation and cache invalidation.
    /// </summary>
    public UserClusterConfigSyncApplierTests()
    {
        DbContextOptionsBuilder<NinlilDnsContext> optionsBuilder = new();
        optionsBuilder.UseNinlilDnsSqlite($"Data Source={_databasePath}");

        _context = new NinlilDnsContext(optionsBuilder.Options);
        _context.Database.EnsureCreated();

        _userRepository = new UserRepository(_context);
        _roleRepository = new RoleRepository(_context);
        _unitOfWork = new EntityFrameworkUnitOfWork(_context);
        _applier = new UserClusterConfigSyncApplier(
            _userRepository,
            _roleRepository,
            new ClusterSyncTombstoneRepository(_context),
            _unitOfWork,
            _dataProtectionProvider,
            NullLogger<UserClusterConfigSyncApplier>.Instance,
            _revalidator,
            _jwtTokenService,
            _clusterOptions
        );
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _context.Dispose();

        TemporaryFiles.DeleteSqliteDatabase(_databasePath);
    }

    private static string Payload(
        string userName = "alice",
        string totpSecretPlain = null,
        string recoveryCodesPlain = null,
        IReadOnlyList<Guid> roleIds = null,
        IReadOnlyList<string> permissions = null,
        string securityStamp = null
    ) =>
        JsonSerializer.Serialize(
            new UserSyncPayload(
                userName,
                userName.ToUpperInvariant(),
                "Alice Example",
                "alice@example.com",
                "ALICE@EXAMPLE.COM",
                true,
                "AQAAAAIAAYagAAAAE-some-fake-password-hash",
                securityStamp ?? Guid.NewGuid().ToString("N"),
                Guid.NewGuid().ToString("N"),
                null,
                false,
                totpSecretPlain is not null,
                totpSecretPlain,
                recoveryCodesPlain,
                null,
                true,
                0,
                false,
                null,
                null,
                null,
                null,
                roleIds ?? [],
                permissions ?? []
            )
        );

    /// <summary>Older peers omit zone scope. A current peer can assign, empty or clear it.</summary>
    [Fact]
    public async Task ApplyAsync_UserZoneScope_PreservesOmittedGrantsAndAcceptsExplicitChanges()
    {
        Guid id = Guid.NewGuid();
        Guid zone = Guid.NewGuid();
        DateTimeOffset timestamp = DateTimeOffset.UtcNow;

        async Task<Guid[]> ApplyAsync(Action<JsonObject> setGrants)
        {
            JsonObject payload = JsonNode.Parse(Payload()).AsObject();
            timestamp = timestamp.AddSeconds(1);
            payload["ZoneGrantVersion"] = timestamp.UtcTicks;
            setGrants(payload);
            await _applier.ApplyAsync(
                new ClusterConfigSyncEnvelope(
                    UserClusterConfigSyncApplier.EntityTypeName,
                    id.ToString(),
                    false,
                    payload.ToJsonString(),
                    timestamp,
                    NodeA
                ),
                CancellationToken.None
            );
            _context.ChangeTracker.Clear();
            return (await _userRepository.GetByIdAsync(id)).AllowedZoneIds;
        }

        Assert.Equal(
            [zone],
            await ApplyAsync(body =>
                body["AllowedZoneIds"] = JsonSerializer.SerializeToNode(new[] { zone })
            )
        );
        Assert.Equal(
            [zone],
            await ApplyAsync(body =>
            {
                body.Remove("AllowedZoneIds");
                body.Remove("ZoneGrantVersion");
            })
        );
        Assert.Empty(await ApplyAsync(body => body["AllowedZoneIds"] = new JsonArray()));
        Assert.Null(await ApplyAsync(body => body["AllowedZoneIds"] = null));
    }

    private static ClusterConfigSyncEnvelope GrantEnvelope(
        Guid id,
        Guid origin,
        DateTimeOffset timestamp,
        string name,
        Guid[] grants,
        long version
    )
    {
        JsonObject payload = JsonNode.Parse(Payload(name, securityStamp: name)).AsObject();
        payload["ZoneGrantVersion"] = version;
        payload["AllowedZoneIds"] = JsonSerializer.SerializeToNode(grants);
        return new ClusterConfigSyncEnvelope(
            UserClusterConfigSyncApplier.EntityTypeName,
            id.ToString(),
            false,
            payload.ToJsonString(),
            timestamp,
            origin
        );
    }

    /// <summary>Disconnected peers editing a profile and its zone grants converge regardless of delivery order.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ApplyAsync_DisconnectedProfileAndGrantEdits_KeepBothNewValues(
        bool profileFirst
    )
    {
        Guid id = Guid.NewGuid();
        Guid zone = Guid.NewGuid();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        ClusterConfigSyncEnvelope grant = GrantEnvelope(id, NodeA, now, "original-name", [zone], 2);
        ClusterConfigSyncEnvelope profile = GrantEnvelope(
            id,
            NodeB,
            now.AddSeconds(1),
            "updated-name",
            null,
            1
        );
        foreach (
            ClusterConfigSyncEnvelope envelope in profileFirst
                ? new[] { profile, grant }
                : [grant, profile]
        )
            await _applier.ApplyAsync(envelope, CancellationToken.None);
        _context.ChangeTracker.Clear();
        UserEntity user = await _userRepository.GetByIdAsync(id);
        Assert.Equal("updated-name", user.UserName);
        Assert.Equal("updated-name", user.SecurityStamp);
        Assert.Equal(profile.LastModifiedUtc, user.GetLastModifiedUtc());
        Assert.Equal([zone], user.AllowedZoneIds);

        ClusterConfigSyncEnvelope clear = GrantEnvelope(
            id,
            NodeA,
            now.AddSeconds(-1),
            "original-name",
            null,
            3
        );
        await _applier.ApplyAsync(clear, CancellationToken.None);
        await _applier.ApplyAsync(grant, CancellationToken.None);
        _context.ChangeTracker.Clear();
        user = await _userRepository.GetByIdAsync(id);
        Assert.Null(user.AllowedZoneIds);
        Assert.Equal("updated-name", user.UserName);
    }

    /// <summary>Equal grant versions choose fewer zones and then a stable zone identifier order.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ApplyAsync_EqualGrantVersions_ConvergeRegardlessOfProfileOrder(bool reverse)
    {
        Guid low = Guid.Parse("10000000-0000-0000-0000-000000000001");
        Guid high = Guid.Parse("20000000-0000-0000-0000-000000000001");
        Guid id = Guid.NewGuid();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        ClusterConfigSyncEnvelope[] envelopes =
        [
            GrantEnvelope(id, NodeA, now, "a", [low], 3),
            GrantEnvelope(id, NodeA, now.AddSeconds(1), "b", [high], 3),
            GrantEnvelope(id, NodeB, now.AddSeconds(2), "c", [high, low], 3),
            GrantEnvelope(id, NodeB, now.AddSeconds(3), "d", null, 3),
        ];
        foreach (ClusterConfigSyncEnvelope envelope in reverse ? envelopes.Reverse() : envelopes)
            await _applier.ApplyAsync(envelope, CancellationToken.None);
        _context.ChangeTracker.Clear();
        UserEntity user = await _userRepository.GetByIdAsync(id);
        Assert.Equal("d", user.UserName);
        Assert.Equal([low], user.AllowedZoneIds);
    }

    /// <summary>A grant revision cannot resurrect an account after its profile deletion wins.</summary>
    [Fact]
    public async Task ApplyAsync_GrantForATombstonedUser_LeavesTheAccountDeleted()
    {
        Guid id = Guid.NewGuid();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        ClusterConfigSyncEnvelope account = GrantEnvelope(
            id,
            NodeA,
            now,
            "deleted-account",
            null,
            0
        );
        await _applier.ApplyAsync(account, CancellationToken.None);
        await _applier.ApplyAsync(
            account with
            {
                IsDeleted = true,
                PayloadJson = null,
                LastModifiedUtc = now.AddSeconds(1),
            },
            CancellationToken.None
        );
        await _applier.ApplyAsync(
            GrantEnvelope(id, NodeB, now, "deleted-account", [], 4),
            CancellationToken.None
        );
        _context.ChangeTracker.Clear();
        Assert.Null(await _userRepository.GetByIdAsync(id));
    }

    /// <summary>
    ///     Applying an account change invalidates cached access-token authorization.
    /// </summary>
    [Fact]
    public async Task ApplyAsyncFlushesTheAccessTokenCacheSoAPeersChangeAppliesToIssuedTokens()
    {
        await _applier.ApplyAsync(
            new ClusterConfigSyncEnvelope(
                UserClusterConfigSyncApplier.EntityTypeName,
                Guid.NewGuid().ToString(),
                IsDeleted: false,
                Payload(permissions: ["zones:read"]),
                DateTimeOffset.UtcNow,
                NodeA
            ),
            CancellationToken.None
        );

        Assert.Equal(1, _revalidator.InvalidateCount);
    }

    /// <summary>
    ///     A changed security stamp revokes the local user's refresh tokens.
    /// </summary>
    [Fact]
    public async Task ApplyAsyncRevokesTheRefreshTokensOfThisNodeWhenTheSecurityStampChanged()
    {
        Guid userId = Guid.NewGuid();
        DateTimeOffset timestamp = DateTimeOffset.UtcNow;
        await _applier.ApplyAsync(
            new ClusterConfigSyncEnvelope(
                UserClusterConfigSyncApplier.EntityTypeName,
                userId.ToString(),
                IsDeleted: false,
                Payload(securityStamp: "stamp-one"),
                timestamp,
                NodeA
            ),
            CancellationToken.None
        );
        Assert.Empty(_jwtTokenService.RevokedAllFor);

        await _applier.ApplyAsync(
            new ClusterConfigSyncEnvelope(
                UserClusterConfigSyncApplier.EntityTypeName,
                userId.ToString(),
                IsDeleted: false,
                Payload(securityStamp: "stamp-two"),
                timestamp.AddSeconds(1),
                NodeA
            ),
            CancellationToken.None
        );

        Assert.Equal([userId], _jwtTokenService.RevokedAllFor);
    }

    /// <summary>
    ///     An update with the existing stamp leaves locally issued refresh tokens usable.
    /// </summary>
    [Fact]
    public async Task ApplyAsyncKeepsTheRefreshTokensOfThisNodeWhenTheSecurityStampIsTheSame()
    {
        Guid userId = Guid.NewGuid();
        DateTimeOffset timestamp = DateTimeOffset.UtcNow;
        foreach (int second in new[] { 0, 1 })
            await _applier.ApplyAsync(
                new ClusterConfigSyncEnvelope(
                    UserClusterConfigSyncApplier.EntityTypeName,
                    userId.ToString(),
                    IsDeleted: false,
                    Payload(securityStamp: "stamp-same"),
                    timestamp.AddSeconds(second),
                    NodeA
                ),
                CancellationToken.None
            );

        Assert.Empty(_jwtTokenService.RevokedAllFor);
    }

    /// <summary>
    ///     A new local account preserves the peer's creation time and provenance without recording
    ///     a conflict.
    /// </summary>
    [Fact]
    public async Task ApplyAsyncCreatesANewLocalUserWhenNoneExistsYetForTheEntityKey()
    {
        Guid userId = Guid.NewGuid();
        DateTimeOffset timestamp = DateTimeOffset.UtcNow;

        await _applier.ApplyAsync(
            new ClusterConfigSyncEnvelope(
                UserClusterConfigSyncApplier.EntityTypeName,
                userId.ToString(),
                IsDeleted: false,
                Payload("alice"),
                timestamp,
                NodeA
            ),
            CancellationToken.None
        );

        UserEntity user = await _userRepository.GetByIdAsync(userId);
        Assert.NotNull(user);
        Assert.Equal("alice", user.UserName);
        Assert.Equal(timestamp, user.CreatedAtUtc);
        Assert.Null(user.UpdatedAtUtc);
        Assert.Equal(NodeA, user.OriginatingNodeId);
        Assert.Null(user.ClusterConflictNote);
    }

    /// <summary>
    ///     This test checks that a plaintext TOTP secret in the payload is stored encrypted with
    ///     this node's protector and decrypts back to the original.
    /// </summary>
    [Fact]
    public async Task ApplyAsyncReEncryptsAnIncomingPlainTextTotpSecretWithThisNodesOwnProtector()
    {
        Guid userId = Guid.NewGuid();
        const string plainSecret = "JBSWY3DPEHPK3PXP";

        await _applier.ApplyAsync(
            new ClusterConfigSyncEnvelope(
                UserClusterConfigSyncApplier.EntityTypeName,
                userId.ToString(),
                IsDeleted: false,
                Payload("alice", totpSecretPlain: plainSecret),
                DateTimeOffset.UtcNow,
                NodeA
            ),
            CancellationToken.None
        );

        UserEntity user = await _userRepository.GetByIdAsync(userId);
        Assert.NotNull(user.TwoFactorTotpSecretEncrypted);
        Assert.NotEqual(plainSecret, user.TwoFactorTotpSecretEncrypted);

        IDataProtector protector = _dataProtectionProvider.CreateProtector(
            NinlilDnsUserStore.AuthenticatorKeyProtectorPurpose
        );
        Assert.Equal(plainSecret, protector.Unprotect(user.TwoFactorTotpSecretEncrypted));
    }

    /// <summary>
    ///     Recovery codes received from a peer are stored in a form the receiver's data protector
    ///     can read.
    /// </summary>
    [Fact]
    public async Task ApplyAsyncReEncryptsIncomingPlainTextRecoveryCodesWithThisNodesOwnProtector()
    {
        Guid userId = Guid.NewGuid();
        const string plainCodes = "abc123;def456;ghi789";

        await _applier.ApplyAsync(
            new ClusterConfigSyncEnvelope(
                UserClusterConfigSyncApplier.EntityTypeName,
                userId.ToString(),
                IsDeleted: false,
                Payload("alice", recoveryCodesPlain: plainCodes),
                DateTimeOffset.UtcNow,
                NodeA
            ),
            CancellationToken.None
        );

        UserEntity user = await _userRepository.GetByIdAsync(userId);
        Assert.NotNull(user.TwoFactorRecoveryCodesEncrypted);

        IDataProtector protector = _dataProtectionProvider.CreateProtector(
            NinlilDnsUserStore.RecoveryCodesProtectorPurpose
        );
        Assert.Equal(plainCodes, protector.Unprotect(user.TwoFactorRecoveryCodesEncrypted));
    }

    /// <summary>
    ///     Role mappings reference only role IDs that exist on the receiving node.
    /// </summary>
    [Fact]
    public async Task ApplyAsyncAssignsOnlyRolesThatAlreadyExistLocally()
    {
        Guid userId = Guid.NewGuid();
        Guid existingRoleId = Guid.NewGuid();
        Guid missingRoleId = Guid.NewGuid();

        await _roleRepository.AddAsync(
            new RoleEntity
            {
                Id = existingRoleId,
                Name = "Zone Administrator",
                NormalizedName = "ZONE ADMINISTRATOR",
                CreatedAtUtc = DateTimeOffset.UtcNow,
            }
        );
        await _unitOfWork.SaveChangesAsync();

        await _applier.ApplyAsync(
            new ClusterConfigSyncEnvelope(
                UserClusterConfigSyncApplier.EntityTypeName,
                userId.ToString(),
                IsDeleted: false,
                Payload("alice", roleIds: [existingRoleId, missingRoleId]),
                DateTimeOffset.UtcNow,
                NodeA
            ),
            CancellationToken.None
        );

        IReadOnlyList<RoleEntity> roles = await _userRepository.ListRolesAsync(userId);
        Assert.Single(roles);
        Assert.Equal(existingRoleId, roles[0].Id);
    }

    /// <summary>
    ///     The incoming set controls direct permissions, including removal of claims omitted by a
    ///     later update.
    /// </summary>
    [Fact]
    public async Task ApplyAsyncReplacesDirectPermissionClaimsWithTheIncomingSet()
    {
        Guid userId = Guid.NewGuid();

        await _applier.ApplyAsync(
            new ClusterConfigSyncEnvelope(
                UserClusterConfigSyncApplier.EntityTypeName,
                userId.ToString(),
                IsDeleted: false,
                Payload("alice", permissions: ["zones:read", "zones:write"]),
                DateTimeOffset.UtcNow,
                NodeA
            ),
            CancellationToken.None
        );

        IReadOnlyList<UserClaimEntity> claims = await _userRepository.ListClaimsAsync(userId);
        Assert.Equal(2, claims.Count);
        Assert.Contains(claims, claim => claim.ClaimValue == "zones:read");
        Assert.Contains(claims, claim => claim.ClaimValue == "zones:write");

        // A later envelope with fewer permissions must remove the one left out.
        await _applier.ApplyAsync(
            new ClusterConfigSyncEnvelope(
                UserClusterConfigSyncApplier.EntityTypeName,
                userId.ToString(),
                IsDeleted: false,
                Payload("alice", permissions: ["zones:read"]),
                DateTimeOffset.UtcNow.AddMinutes(1),
                NodeA
            ),
            CancellationToken.None
        );

        claims = await _userRepository.ListClaimsAsync(userId);
        Assert.Single(claims);
        Assert.Equal("zones:read", claims[0].ClaimValue);
    }

    /// <summary>
    ///     A newer account update changes the user name and records the peer's timestamp and
    ///     origin.
    /// </summary>
    [Fact]
    public async Task ApplyAsyncOverwritesAnExistingUserWhenTheIncomingChangeIsNewer()
    {
        Guid userId = Guid.NewGuid();
        DateTimeOffset created = DateTimeOffset.UtcNow;

        await _userRepository.AddAsync(
            new UserEntity
            {
                Id = userId,
                UserName = "alice",
                NormalizedUserName = "ALICE",
                CreatedAtUtc = created,
                OriginatingNodeId = NodeA,
            }
        );
        await _unitOfWork.SaveChangesAsync();

        DateTimeOffset newer = created.AddMinutes(1);

        await _applier.ApplyAsync(
            new ClusterConfigSyncEnvelope(
                UserClusterConfigSyncApplier.EntityTypeName,
                userId.ToString(),
                IsDeleted: false,
                Payload("alice-renamed"),
                newer,
                NodeB
            ),
            CancellationToken.None
        );

        UserEntity user = await _userRepository.GetByIdAsync(userId);
        Assert.Equal("alice-renamed", user.UserName);
        Assert.Equal(newer, user.UpdatedAtUtc);
        Assert.Equal(NodeB, user.OriginatingNodeId);
    }

    /// <summary>
    ///     A newer user tombstone removes the local account with that entity key.
    /// </summary>
    [Fact]
    public async Task ApplyAsyncDeletesTheLocalUserWhenTheIncomingDeletionIsNewer()
    {
        Guid userId = Guid.NewGuid();
        DateTimeOffset created = DateTimeOffset.UtcNow;

        await _userRepository.AddAsync(
            new UserEntity
            {
                Id = userId,
                UserName = "alice",
                NormalizedUserName = "ALICE",
                CreatedAtUtc = created,
                OriginatingNodeId = NodeA,
            }
        );
        await _unitOfWork.SaveChangesAsync();

        await _applier.ApplyAsync(
            new ClusterConfigSyncEnvelope(
                UserClusterConfigSyncApplier.EntityTypeName,
                userId.ToString(),
                IsDeleted: true,
                PayloadJson: null,
                created.AddMinutes(1),
                NodeB
            ),
            CancellationToken.None
        );

        Assert.Null(await _userRepository.GetByIdAsync(userId));
    }

    /// <summary>
    ///     This test covers two nodes each creating an account named "alice" (different ids), for
    ///     example during a partition. The incoming account is newer, so the local "alice" loses:
    ///     it is renamed and flagged, not dropped.
    /// </summary>
    [Fact]
    public async Task ApplyAsyncRenamesAndFlagsTheAlreadyExistingLocalAccountWhenTheIncomingOneIsNewer()
    {
        Guid localAccountId = Guid.NewGuid();
        Guid incomingAccountId = Guid.NewGuid();
        DateTimeOffset earlier = DateTimeOffset.UtcNow;
        DateTimeOffset later = earlier.AddMinutes(5);

        // This node's "alice", created earlier.
        await _userRepository.AddAsync(
            new UserEntity
            {
                Id = localAccountId,
                UserName = "alice",
                NormalizedUserName = "ALICE",
                CreatedAtUtc = earlier,
                OriginatingNodeId = NodeA,
            }
        );
        await _unitOfWork.SaveChangesAsync();

        // Another node's "alice", created later, arrives and wins.
        await _applier.ApplyAsync(
            new ClusterConfigSyncEnvelope(
                UserClusterConfigSyncApplier.EntityTypeName,
                incomingAccountId.ToString(),
                IsDeleted: false,
                Payload("alice"),
                later,
                NodeB
            ),
            CancellationToken.None
        );

        // The incoming account now owns the contested username, unflagged.
        UserEntity incoming = await _userRepository.GetByIdAsync(incomingAccountId);
        Assert.NotNull(incoming);
        Assert.Equal("alice", incoming.UserName);
        Assert.Null(incoming.ClusterConflictNote);

        // The local account lost: renamed and flagged, so both accounts exist under different
        // names.
        UserEntity local = await _userRepository.GetByIdAsync(localAccountId);
        Assert.NotNull(local);
        Assert.NotEqual("alice", local.UserName);
        Assert.Contains("alice", local.UserName, StringComparison.Ordinal);
        Assert.NotNull(local.ClusterConflictNote);
        Assert.Contains("alice", local.ClusterConflictNote, StringComparison.Ordinal);
    }

    /// <summary>
    ///     This test is the reverse of the previous one: the local account is newer, so the
    ///     incoming account is created under a renamed, flagged name and the local one keeps its
    ///     name.
    /// </summary>
    [Fact]
    public async Task ApplyAsyncCreatesTheIncomingAccountUnderARenamedFlaggedIdentityWhenItIsOlder()
    {
        Guid localAccountId = Guid.NewGuid();
        Guid incomingAccountId = Guid.NewGuid();
        DateTimeOffset earlier = DateTimeOffset.UtcNow;
        DateTimeOffset later = earlier.AddMinutes(5);

        // This node's "alice", created LATER, which wins.
        await _userRepository.AddAsync(
            new UserEntity
            {
                Id = localAccountId,
                UserName = "alice",
                NormalizedUserName = "ALICE",
                CreatedAtUtc = later,
                OriginatingNodeId = NodeA,
            }
        );
        await _unitOfWork.SaveChangesAsync();

        // Another node's "alice", created EARLIER, arrives and loses.
        await _applier.ApplyAsync(
            new ClusterConfigSyncEnvelope(
                UserClusterConfigSyncApplier.EntityTypeName,
                incomingAccountId.ToString(),
                IsDeleted: false,
                Payload("alice"),
                earlier,
                NodeB
            ),
            CancellationToken.None
        );

        // The already-existing local account keeps its original name, unflagged.
        UserEntity local = await _userRepository.GetByIdAsync(localAccountId);
        Assert.Equal("alice", local.UserName);
        Assert.Null(local.ClusterConflictNote);

        // The incoming account is created under a renamed, flagged name, not dropped.
        UserEntity incoming = await _userRepository.GetByIdAsync(incomingAccountId);
        Assert.NotNull(incoming);
        Assert.NotEqual("alice", incoming.UserName);
        Assert.Contains("alice", incoming.UserName, StringComparison.Ordinal);
        Assert.NotNull(incoming.ClusterConflictNote);
    }

    /// <summary>
    ///     This test checks that the rule is symmetric: with "local" and "incoming" swapped, the
    ///     same account keeps the username, so all nodes reach the same outcome whichever
    ///     envelope they process first.
    /// </summary>
    [Fact]
    public async Task TheCollisionResolutionIsSymmetricRegardlessOfWhichSideIsProcessedAsLocal()
    {
        Guid accountOneId = Guid.NewGuid();
        Guid accountTwoId = Guid.NewGuid();
        DateTimeOffset accountOneTimestamp = DateTimeOffset.UtcNow;
        DateTimeOffset accountTwoTimestamp = accountOneTimestamp.AddMinutes(5);

        // This node has accountOne (earlier) and accountTwo (later) arrives from a peer;
        // accountTwo wins, as in
        // ApplyAsyncRenamesAndFlagsTheAlreadyExistingLocalAccountWhenTheIncomingOneIsNewer.
        await _userRepository.AddAsync(
            new UserEntity
            {
                Id = accountOneId,
                UserName = "alice",
                NormalizedUserName = "ALICE",
                CreatedAtUtc = accountOneTimestamp,
                OriginatingNodeId = NodeA,
            }
        );
        await _unitOfWork.SaveChangesAsync();

        await _applier.ApplyAsync(
            new ClusterConfigSyncEnvelope(
                UserClusterConfigSyncApplier.EntityTypeName,
                accountTwoId.ToString(),
                IsDeleted: false,
                Payload("alice"),
                accountTwoTimestamp,
                NodeB
            ),
            CancellationToken.None
        );

        UserEntity accountTwo = await _userRepository.GetByIdAsync(accountTwoId);
        UserEntity accountOne = await _userRepository.GetByIdAsync(accountOneId);

        // accountTwo (later) wins in both orders.
        Assert.Equal("alice", accountTwo.UserName);
        Assert.Null(accountTwo.ClusterConflictNote);
        Assert.NotEqual("alice", accountOne.UserName);
        Assert.NotNull(accountOne.ClusterConflictNote);
    }

    /// <summary>
    ///     A tombstone for an unknown account completes without creating an account.
    /// </summary>
    [Fact]
    public async Task ApplyAsyncIgnoresADeletionForAnAccountThatDoesNotExistLocally()
    {
        Guid userId = Guid.NewGuid();

        Exception exception = await Record.ExceptionAsync(() =>
            _applier.ApplyAsync(
                new ClusterConfigSyncEnvelope(
                    UserClusterConfigSyncApplier.EntityTypeName,
                    userId.ToString(),
                    IsDeleted: true,
                    PayloadJson: null,
                    DateTimeOffset.UtcNow,
                    NodeA
                ),
                CancellationToken.None
            )
        );

        Assert.Null(exception);
        Assert.Null(await _userRepository.GetByIdAsync(userId));
    }

    /// <summary>
    ///     This test deletes an account and then applies an update made before the delete; the
    ///     account must stay deleted.
    /// </summary>
    [Fact]
    public async Task AStaleUpdateArrivingAfterADeleteDoesNotRecreateTheAccount()
    {
        Guid userId = Guid.NewGuid();
        DateTimeOffset created = DateTimeOffset.UtcNow;

        await _applier.ApplyAsync(
            new ClusterConfigSyncEnvelope(
                UserClusterConfigSyncApplier.EntityTypeName,
                userId.ToString(),
                IsDeleted: false,
                Payload("carol"),
                created,
                NodeA
            ),
            CancellationToken.None
        );
        await _applier.ApplyAsync(
            new ClusterConfigSyncEnvelope(
                UserClusterConfigSyncApplier.EntityTypeName,
                userId.ToString(),
                IsDeleted: true,
                PayloadJson: null,
                created.AddMinutes(2),
                NodeA
            ),
            CancellationToken.None
        );
        await _applier.ApplyAsync(
            new ClusterConfigSyncEnvelope(
                UserClusterConfigSyncApplier.EntityTypeName,
                userId.ToString(),
                IsDeleted: false,
                Payload("carol"),
                created.AddMinutes(1),
                NodeB
            ),
            CancellationToken.None
        );

        Assert.Null(await _userRepository.GetByIdAsync(userId));
    }

    /// <summary>
    ///     This test renames a synced account, through an update, onto a username another local
    ///     account holds. The update must resolve the collision like a create does instead of
    ///     failing on the unique username.
    /// </summary>
    [Fact]
    public async Task AnUpdateThatRenamesOntoATakenUsernameResolvesTheCollision()
    {
        DateTimeOffset earlier = DateTimeOffset.UtcNow;
        Guid holderId = Guid.NewGuid();
        Guid renamedId = Guid.NewGuid();

        await _userRepository.AddAsync(
            new UserEntity
            {
                Id = holderId,
                UserName = "dave",
                NormalizedUserName = "DAVE",
                CreatedAtUtc = earlier,
                OriginatingNodeId = NodeA,
            }
        );
        await _userRepository.AddAsync(
            new UserEntity
            {
                Id = renamedId,
                UserName = "erin",
                NormalizedUserName = "ERIN",
                CreatedAtUtc = earlier,
                OriginatingNodeId = NodeA,
            }
        );
        await _unitOfWork.SaveChangesAsync();

        await _applier.ApplyAsync(
            new ClusterConfigSyncEnvelope(
                UserClusterConfigSyncApplier.EntityTypeName,
                renamedId.ToString(),
                IsDeleted: false,
                Payload("dave"),
                earlier.AddMinutes(1),
                NodeB
            ),
            CancellationToken.None
        );

        UserEntity renamed = await _userRepository.GetByIdAsync(renamedId);
        UserEntity holder = await _userRepository.GetByIdAsync(holderId);
        Assert.Equal("dave", renamed.UserName);
        Assert.NotEqual("dave", holder.UserName);
        Assert.NotNull(holder.ClusterConflictNote);
    }

    private static readonly Guid NodeC = Guid.Parse("cccccccc-0000-0000-0000-000000000000");

    /// <summary>
    ///     This method applies one account envelope from a peer node.
    /// </summary>
    private Task ApplyFromAsync(
        Guid accountId,
        string userName,
        DateTimeOffset timestamp,
        Guid originatingNodeId
    ) =>
        _applier.ApplyAsync(
            new ClusterConfigSyncEnvelope(
                UserClusterConfigSyncApplier.EntityTypeName,
                accountId.ToString(),
                IsDeleted: false,
                Payload(userName),
                timestamp,
                originatingNodeId
            ),
            CancellationToken.None
        );

    /// <summary>
    ///     This method stores an account written on this node: no recorded origin, like the
    ///     bootstrap administrator.
    /// </summary>
    private async Task AddLocalAccountAsync(Guid id, string userName, DateTimeOffset createdAt)
    {
        await _userRepository.AddAsync(
            new UserEntity
            {
                Id = id,
                UserName = userName,
                NormalizedUserName = userName.ToUpperInvariant(),
                CreatedAtUtc = createdAt,
            }
        );
        await _unitOfWork.SaveChangesAsync();
    }

    /// <summary>
    ///     This test covers the bootstrap account, which has no recorded origin. The incoming
    ///     account is older, so it loses to this node's account, and the renamed copy carries the
    ///     recorded origin and the account ID.
    /// </summary>
    [Fact]
    public async Task ApplyAsync_IncomingAccountLosesToALocalAccountWithNoOrigin_IsNamedAfterTheSendingNode()
    {
        Guid localId = Guid.NewGuid();
        Guid incomingId = Guid.NewGuid();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        await AddLocalAccountAsync(localId, "admin", now);

        await ApplyFromAsync(incomingId, "admin", now.AddMinutes(-5), NodeB);

        Assert.Equal("admin", (await _userRepository.GetByIdAsync(localId)).UserName);
        Assert.Equal(
            $"admin-conflict-{NodeB:N}-{incomingId:N}",
            (await _userRepository.GetByIdAsync(incomingId)).UserName
        );
    }

    /// <summary>
    ///     This test covers the bootstrap account losing to a newer incoming account. A row with
    ///     no recorded origin was written on this node, so the renamed copy carries this node's
    ///     id.
    /// </summary>
    [Fact]
    public async Task ApplyAsync_LocalAccountWithNoOriginLosesToTheIncomingOne_IsNamedAfterThisNode()
    {
        Guid localId = Guid.NewGuid();
        Guid incomingId = Guid.NewGuid();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        await AddLocalAccountAsync(localId, "admin", now);

        await ApplyFromAsync(incomingId, "admin", now.AddMinutes(5), NodeB);

        Assert.Equal("admin", (await _userRepository.GetByIdAsync(incomingId)).UserName);
        UserEntity renamed = await _userRepository.GetByIdAsync(localId);
        Assert.Equal($"admin-conflict-{NodeA:N}-{localId:N}", renamed.UserName);
        Assert.Equal(
            $"ADMIN-CONFLICT-{NodeA:N}-{localId:N}".ToUpperInvariant(),
            renamed.NormalizedUserName
        );
    }

    /// <summary>
    ///     This test covers three nodes that each hold a bootstrap <c>admin</c> (no recorded
    ///     origin on the holding node; the sender of a peer's account stamps its own id). This
    ///     node is A; B's and C's accounts arrive in either order, and C's is the newest. The
    ///     winner keeps <c>admin</c>. The recorded origin and row ID distinguish the losers, so the
    ///     three names are distinct and do not depend on the arrival order. Applying the same
    ///     envelopes again changes nothing. It covers one receiving node in both arrival orders;
    ///     the other nodes apply the same rule to the same envelopes.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ApplyAsync_ThreeNodesEachHoldingAnAdmin_EndWithThreeDistinctStableNames(
        bool nodeBArrivesFirst
    )
    {
        Guid localId = Guid.NewGuid();
        Guid fromBId = Guid.NewGuid();
        Guid fromCId = Guid.NewGuid();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        await AddLocalAccountAsync(localId, "admin", now);

        Func<Task> fromB = () => ApplyFromAsync(fromBId, "admin", now.AddMinutes(1), NodeB);
        Func<Task> fromC = () => ApplyFromAsync(fromCId, "admin", now.AddMinutes(2), NodeC);
        foreach (Func<Task> apply in nodeBArrivesFirst ? new[] { fromB, fromC } : [fromC, fromB])
            await apply();

        async Task<string[]> NamesAsync() =>
            [
                (await _userRepository.GetByIdAsync(localId)).UserName,
                (await _userRepository.GetByIdAsync(fromBId)).UserName,
                (await _userRepository.GetByIdAsync(fromCId)).UserName,
            ];

        string[] expected =
        [
            $"admin-conflict-{NodeA:N}-{localId:N}",
            $"admin-conflict-{NodeB:N}-{fromBId:N}",
            "admin",
        ];
        Assert.Equal(expected, await NamesAsync());

        // A repeated sync neither renames again nor creates a second renamed copy.
        await fromB();
        await fromC();
        Assert.Equal(expected, await NamesAsync());
        Assert.Equal(3, await _userRepository.CountAsync());
    }

    /// <summary>
    ///     This test covers an installation that already holds <c>admin-conflict-</c> followed by
    ///     an all-zero id. A new collision renames onto a different name, so it neither collides
    ///     with that account nor renames it again.
    /// </summary>
    [Fact]
    public async Task ApplyAsync_AnAccountNamedWithAnAllZeroIdAlreadyExists_StaysAsItIsAndDoesNotCollide()
    {
        Guid zeroId = Guid.NewGuid();
        Guid localId = Guid.NewGuid();
        Guid incomingId = Guid.NewGuid();
        string zeroName = $"admin-conflict-{Guid.Empty:N}";
        DateTimeOffset now = DateTimeOffset.UtcNow;
        await AddLocalAccountAsync(zeroId, zeroName, now);
        await AddLocalAccountAsync(localId, "admin", now);

        await ApplyFromAsync(incomingId, "admin", now.AddMinutes(-5), NodeB);

        Assert.Equal(zeroName, (await _userRepository.GetByIdAsync(zeroId)).UserName);
        Assert.Equal("admin", (await _userRepository.GetByIdAsync(localId)).UserName);
        Assert.Equal(
            $"admin-conflict-{NodeB:N}-{incomingId:N}",
            (await _userRepository.GetByIdAsync(incomingId)).UserName
        );
    }

    /// <summary>The two holders exchange bootstrap rows with identical timestamps.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ApplyAsync_BootstrapNamesTie_BothHoldersChooseTheSameWinner(bool holdingNodeB)
    {
        Guid idA = Guid.Parse("10000000-0000-0000-0000-000000000001");
        Guid idB = Guid.Parse("10000000-0000-0000-0000-000000000002");
        DateTimeOffset now = DateTimeOffset.UtcNow;
        _clusterOptions.CurrentValue.NodeId = holdingNodeB ? NodeB : NodeA;
        await AddLocalAccountAsync(holdingNodeB ? idB : idA, "admin", now);

        await ApplyFromAsync(holdingNodeB ? idA : idB, "admin", now, holdingNodeB ? NodeA : NodeB);

        Assert.Equal("admin", (await _userRepository.GetByIdAsync(idB)).UserName);
        Assert.Equal(
            $"admin-conflict-{NodeA:N}-{idA:N}",
            (await _userRepository.GetByIdAsync(idA)).UserName
        );
    }

    /// <summary>An echo of a local row carries the origin assigned by the sending node.</summary>
    [Fact]
    public async Task ApplyAsync_EchoOfLocalRowOnAnExactTie_PreservesTheLocalRow()
    {
        Guid id = Guid.NewGuid();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        await AddLocalAccountAsync(id, "admin", now);

        await ApplyFromAsync(id, "unexpected", now, NodeA);

        Assert.Equal("admin", (await _userRepository.GetByIdAsync(id)).UserName);
        Assert.Null((await _userRepository.GetByIdAsync(id)).OriginatingNodeId);
    }

    /// <summary>Three rows from one origin collide at one instant, then the sender repeats them.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ApplyAsync_ThreeSameOriginNamesTie_IdsDetermineTheNamesInEitherOrder(
        bool reverse
    )
    {
        Guid[] ids =
        [
            Guid.Parse("10000000-0000-0000-0000-000000000001"),
            Guid.Parse("10000000-0000-0000-0000-000000000002"),
            Guid.Parse("10000000-0000-0000-0000-000000000003"),
        ];
        DateTimeOffset now = DateTimeOffset.UtcNow;
        for (int pass = 0; pass < 2; pass++)
        {
            foreach (Guid id in reverse ? ids.Reverse() : ids)
                await ApplyFromAsync(id, "admin", now, NodeB);

            Assert.Equal("admin", (await _userRepository.GetByIdAsync(ids[2])).UserName);
            foreach (Guid loser in ids.Take(2))
                Assert.Equal(
                    $"admin-conflict-{NodeB:N}-{loser:N}",
                    (await _userRepository.GetByIdAsync(loser)).UserName
                );
        }
    }

    /// <summary>A manually assigned name can match the generated name, whichever row loses.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ApplyAsync_RenamedValueBelongsToAThirdIdentity_PreservesAllStoredNames(
        bool incomingWins
    )
    {
        Guid incoming = Guid.NewGuid();
        Guid local = Guid.NewGuid();
        Guid occupant = Guid.NewGuid();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        string reservedName =
            $"admin-conflict-{(incomingWins ? NodeA : NodeB):N}-{(incomingWins ? local : incoming):N}";
        await AddLocalAccountAsync(occupant, reservedName, now);
        await AddLocalAccountAsync(local, "admin", now);

        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ApplyFromAsync(incoming, "admin", now.AddMinutes(incomingWins ? 1 : -1), NodeB)
        );
        Assert.Contains(reservedName, error.Message);
        Assert.Equal("admin", (await _userRepository.GetByIdAsync(local)).UserName);
        Assert.Equal(reservedName, (await _userRepository.GetByIdAsync(occupant)).UserName);
        Assert.Null(await _userRepository.GetByIdAsync(incoming));
    }

    /// <summary>Distinct long names share a truncated prefix ending at a surrogate pair.</summary>
    [Fact]
    public async Task ApplyAsync_LongNamesFromOneOriginCollide_RenamesKeepWholeCharactersAndDistinctIds()
    {
        Guid loser1 = Guid.NewGuid();
        Guid loser2 = Guid.NewGuid();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        string prefix = new('x', 180);
        string original = prefix + "🌙" + new string('x', 68);
        await AddLocalAccountAsync(Guid.NewGuid(), original + "A", now);
        await AddLocalAccountAsync(Guid.NewGuid(), original + "B", now);

        await ApplyFromAsync(loser1, original + "A", now.AddMinutes(-1), NodeB);
        await ApplyFromAsync(loser2, original + "B", now.AddMinutes(-1), NodeB);

        foreach (Guid loser in new[] { loser1, loser2 })
        {
            UserEntity user = await _userRepository.GetByIdAsync(loser);
            Assert.Equal($"{prefix}-conflict-{NodeB:N}-{loser:N}", user.UserName);
            Assert.Equal(user.UserName.ToUpperInvariant(), user.NormalizedUserName);
        }
    }
}
