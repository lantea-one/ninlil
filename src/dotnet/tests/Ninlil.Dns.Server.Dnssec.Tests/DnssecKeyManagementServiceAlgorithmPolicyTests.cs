using Microsoft.AspNetCore.DataProtection;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Exceptions;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Server.Dnssec.Tests.Fakes;

// Define our namespace.
namespace Ninlil.Dns.Server.Dnssec.Tests;

/// <summary>
///     This class tests how <see cref="DnssecKeyManagementService.GenerateKeyAsync" /> applies
///     <see cref="DnssecAlgorithmPolicyOptions" />, which is how the <c>FIPS</c> preset limits the
///     algorithms of new keys. It uses an in-memory key repository, a no-op unit of work and a
///     fixed options monitor.
/// </summary>
public sealed class DnssecKeyManagementServiceAlgorithmPolicyTests
{
    /// <summary>
    ///     Provides an in-memory key repository so the policy tests can inspect persistence without
    ///     a database.
    /// </summary>
    private sealed class InMemoryDnssecKeyRepository : IDnssecKeyRepository
    {
        /// <summary>
        ///     Holds the key entities directly so writes and their absence are visible to the
        ///     tests.
        /// </summary>
        public readonly List<DnssecKeyEntity> Items = [];

        /// <summary>
        ///     Returns the matching key entity or null when the identifier is missing.
        /// </summary>
        public Task<DnssecKeyEntity> GetByIdAsync(
            Guid id,
            CancellationToken stoppingToken = default
        ) => Task.FromResult(Items.FirstOrDefault(item => item.Id == id));

        /// <summary>
        ///     Returns a snapshot of the keys with the optional repository predicate applied.
        /// </summary>
        public Task<IReadOnlyList<DnssecKeyEntity>> ListAsync(
            System.Linq.Expressions.Expression<Func<DnssecKeyEntity, bool>> predicate = null,
            CancellationToken stoppingToken = default
        ) =>
            Task.FromResult<IReadOnlyList<DnssecKeyEntity>>(
                predicate is null ? [.. Items] : [.. Items.Where(predicate.Compile())]
            );

        /// <summary>
        ///     Makes the added key immediately visible in the in-memory store.
        /// </summary>
        public Task AddAsync(DnssecKeyEntity entity, CancellationToken stoppingToken = default)
        {
            Items.Add(entity);
            return Task.CompletedTask;
        }

        /// <summary>
        ///     Leaves tracked entities in place because mutations already affect the stored
        ///     reference.
        /// </summary>
        public void Update(DnssecKeyEntity entity) { }

        /// <summary>
        ///     Removes the entity from the store used for persistence assertions.
        /// </summary>
        public void Remove(DnssecKeyEntity entity) => Items.Remove(entity);

        /// <summary>
        ///     Returns the key entities associated with the requested zone.
        /// </summary>
        public Task<IReadOnlyList<DnssecKeyEntity>> ListByZoneIdAsync(
            Guid zoneId,
            CancellationToken stoppingToken = default
        ) =>
            Task.FromResult<IReadOnlyList<DnssecKeyEntity>>([
                .. Items.Where(item => item.ZoneId == zoneId),
            ]);

        /// <summary>
        ///     Applies stable role and creation-time ordering before paging the keys for one zone.
        /// </summary>
        public Task<IReadOnlyList<DnssecKeyEntity>> SearchByZoneIdAsync(
            Guid zoneId,
            int skip,
            int take,
            CancellationToken stoppingToken = default
        ) =>
            Task.FromResult<IReadOnlyList<DnssecKeyEntity>>([
                .. Items
                    .Where(item => item.ZoneId == zoneId)
                    .OrderBy(item => item.Role)
                    .ThenBy(item => item.CreatedAtUtc)
                    .Skip(skip)
                    .Take(take),
            ]);

        /// <summary>
        ///     Counts only the keys that belong to the requested zone.
        /// </summary>
        public Task<int> CountByZoneIdAsync(
            Guid zoneId,
            CancellationToken stoppingToken = default
        ) => Task.FromResult(Items.Count(item => item.ZoneId == zoneId));
    }

    /// <summary>
    ///     Completes persistence calls in fixtures whose repository updates are visible
    ///     immediately.
    /// </summary>
    private sealed class NoOpUnitOfWork : IUnitOfWork
    {
        /// <summary>
        ///     Returns zero affected rows because this in-memory fixture has no separate commit
        ///     phase.
        /// </summary>
        public Task<int> SaveChangesAsync(CancellationToken stoppingToken = default) =>
            Task.FromResult(0);
    }

    private static DnssecKeyManagementService CreateService(
        params DnssecAlgorithmEnum[] allowedAlgorithms
    ) =>
        new(
            new InMemoryDnssecKeyRepository(),
            new NoOpUnitOfWork(),
            new EphemeralDataProtectionProvider(),
            new StaticOptionsMonitor<DnssecAlgorithmPolicyOptions>(
                new DnssecAlgorithmPolicyOptions { AllowedAlgorithms = [.. allowedAlgorithms] }
            )
        );

    /// <summary>
    ///     Checks that creating an Ed25519 key succeeds when there is no configured algorithm
    ///     policy.
    /// </summary>
    [Fact]
    public async Task NoPolicyAtAllAllowsEveryRegisteredAlgorithm()
    {
        DnssecKeyManagementService service = new(
            new InMemoryDnssecKeyRepository(),
            new NoOpUnitOfWork(),
            new EphemeralDataProtectionProvider()
        );

        DnssecKeyEntity key = await service.GenerateKeyAsync(
            Guid.NewGuid(),
            DnssecKeyRoleEnum.Ksk,
            DnssecAlgorithmEnum.Ed25519
        );

        Assert.Equal(DnssecAlgorithmEnum.Ed25519, key.Algorithm);
    }

    /// <summary>
    ///     Checks that an empty allowlist still permits a supported modern signing algorithm.
    /// </summary>
    [Fact]
    public async Task AnEmptyAllowedAlgorithmsListMeansNoRestriction()
    {
        DnssecKeyManagementService service = CreateService();

        DnssecKeyEntity key = await service.GenerateKeyAsync(
            Guid.NewGuid(),
            DnssecKeyRoleEnum.Ksk,
            DnssecAlgorithmEnum.Ed25519
        );

        Assert.Equal(DnssecAlgorithmEnum.Ed25519, key.Algorithm);
    }

    /// <summary>
    ///     Checks that an explicitly permitted P-256 algorithm is used for the generated key.
    /// </summary>
    [Fact]
    public async Task AnAllowedAlgorithmGeneratesSuccessfully()
    {
        DnssecKeyManagementService service = CreateService(
            DnssecAlgorithmEnum.RsaSha256,
            DnssecAlgorithmEnum.EcdsaP256Sha256,
            DnssecAlgorithmEnum.EcdsaP384Sha384
        );

        DnssecKeyEntity key = await service.GenerateKeyAsync(
            Guid.NewGuid(),
            DnssecKeyRoleEnum.Ksk,
            DnssecAlgorithmEnum.EcdsaP256Sha256,
            keySizeBits: 256
        );

        Assert.Equal(DnssecAlgorithmEnum.EcdsaP256Sha256, key.Algorithm);
    }

    /// <summary>
    ///     Checks that a policy-denied algorithm produces a validation error without writing a key
    ///     to the repository.
    /// </summary>
    [Fact]
    public async Task ADisallowedAlgorithmIsRejectedBeforeAnyKeyMaterialIsGenerated()
    {
        InMemoryDnssecKeyRepository repository = new();
        DnssecKeyManagementService service = new(
            repository,
            new NoOpUnitOfWork(),
            new EphemeralDataProtectionProvider(),
            new StaticOptionsMonitor<DnssecAlgorithmPolicyOptions>(
                new DnssecAlgorithmPolicyOptions
                {
                    AllowedAlgorithms =
                    [
                        DnssecAlgorithmEnum.RsaSha256,
                        DnssecAlgorithmEnum.EcdsaP256Sha256,
                        DnssecAlgorithmEnum.EcdsaP384Sha384,
                    ],
                }
            )
        );

        await Assert.ThrowsAsync<ValidationException>(() =>
            service.GenerateKeyAsync(
                Guid.NewGuid(),
                DnssecKeyRoleEnum.Ksk,
                DnssecAlgorithmEnum.Ed25519
            )
        );

        Assert.Empty(repository.Items);
    }
}
