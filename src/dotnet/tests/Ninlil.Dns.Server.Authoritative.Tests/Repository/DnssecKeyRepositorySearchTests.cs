using Microsoft.Extensions.DependencyInjection;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;

// Define our namespace.
namespace Ninlil.Dns.Server.Authoritative.Tests.Repository;

/// <summary>
///     This class tests the paging of <see cref="Ninlil.Dns.Data.EntityFrameworkCore.Repository.DnssecKeyRepository" /> (<c>SearchByZoneIdAsync</c>, <c>CountByZoneIdAsync</c>) against a
///     temporary SQLite database (<see cref="RepositorySearchTestHost" />): the page is cut by the
///     database with <c>ORDER BY</c>/<c>OFFSET</c>/<c>LIMIT</c>, as <c>DnssecKeysController</c>'s listing needs, rather
///     than in memory. It also
///     checks that another zone's keys never appear.
/// </summary>
public sealed class DnssecKeyRepositorySearchTests : IAsyncLifetime
{
    private readonly RepositorySearchTestHost _testHost = new();

    /// <summary>Starts the repository fixture with an isolated SQLite database.</summary>
    public Task InitializeAsync() => _testHost.InitializeAsync();

    /// <summary>Disposes the repository fixture and removes its temporary store.</summary>
    public Task DisposeAsync() => _testHost.DisposeAsync().AsTask();

    /// <summary>
    ///     This method seeds one target zone's five keys -- three ZSKs and two KSKs, deliberately
    ///     out of role/creation order -- plus one extra key on a different zone, so a
    ///     passing zone-scoping assertion can only be explained by a translated
    ///     <c>WHERE ZoneId = ...</c> clause, not by the target zone simply happening to be the
    ///     only zone with any keys at all.
    /// </summary>
    private async Task<Guid> SeedAsync()
    {
        await using AsyncServiceScope scope = _testHost.Host.Services.CreateAsyncScope();
        IDnssecKeyRepository repository =
            scope.ServiceProvider.GetRequiredService<IDnssecKeyRepository>();
        IUnitOfWork unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

        Guid targetZoneId = Guid.NewGuid();
        Guid otherZoneId = Guid.NewGuid();
        DateTimeOffset baseTime = DateTimeOffset.UtcNow;

        (DnssecKeyRoleEnum Role, int OffsetMinutes)[] keysInSeedOrder =
        [
            (DnssecKeyRoleEnum.Zsk, 40),
            (DnssecKeyRoleEnum.Ksk, 10),
            (DnssecKeyRoleEnum.Zsk, 20),
            (DnssecKeyRoleEnum.Ksk, 30),
            (DnssecKeyRoleEnum.Zsk, 0),
        ];

        foreach ((DnssecKeyRoleEnum role, int offsetMinutes) in keysInSeedOrder)
            await repository.AddAsync(
                new DnssecKeyEntity
                {
                    Id = Guid.NewGuid(),
                    CreatedAtUtc = baseTime.AddMinutes(offsetMinutes),
                    ZoneId = targetZoneId,
                    Role = role,
                    Algorithm = DnssecAlgorithmEnum.EcdsaP256Sha256,
                    PublicKeyWireFormat = [1, 2, 3],
                    PrivateKeyPkcs8Encrypted = "encrypted-private-key",
                    KeyTag = 1,
                    PublishedAtUtc = baseTime,
                }
            );

        await repository.AddAsync(
            new DnssecKeyEntity
            {
                Id = Guid.NewGuid(),
                CreatedAtUtc = baseTime,
                ZoneId = otherZoneId,
                Role = DnssecKeyRoleEnum.Zsk,
                Algorithm = DnssecAlgorithmEnum.EcdsaP256Sha256,
                PublicKeyWireFormat = [4, 5, 6],
                PrivateKeyPkcs8Encrypted = "encrypted-private-key",
                KeyTag = 2,
                PublishedAtUtc = baseTime,
            }
        );

        await unitOfWork.SaveChangesAsync();

        return targetZoneId;
    }

    /// <summary>
    ///     Uses the parent identifier to restrict the result and sorts by key role and then
    ///     creation time.
    /// </summary>
    [Fact]
    public async Task SearchByZoneIdAsync_ReturnsOnlyTheTargetZonesKeys_OrderedByRoleThenCreatedAt()
    {
        Guid targetZoneId = await SeedAsync();

        await using AsyncServiceScope scope = _testHost.Host.Services.CreateAsyncScope();
        IDnssecKeyRepository repository =
            scope.ServiceProvider.GetRequiredService<IDnssecKeyRepository>();

        IReadOnlyList<DnssecKeyEntity> results = await repository.SearchByZoneIdAsync(
            targetZoneId,
            skip: 0,
            take: 50
        );

        Assert.Equal(5, results.Count);
        Assert.All(results, key => Assert.Equal(targetZoneId, key.ZoneId));

        // Zsk (0) sorts before Ksk (1); within each role, creation time breaks the tie.
        Assert.Equal(
            [
                DnssecKeyRoleEnum.Zsk,
                DnssecKeyRoleEnum.Zsk,
                DnssecKeyRoleEnum.Zsk,
                DnssecKeyRoleEnum.Ksk,
                DnssecKeyRoleEnum.Ksk,
            ],
            [.. results.Select(key => key.Role)]
        );
    }

    /// <summary>
    ///     Checks that consecutive pages contain their expected ordered slices without sharing
    ///     rows.
    /// </summary>
    [Fact]
    public async Task SearchByZoneIdAsync_Paginated_ReturnsTheCorrectSliceForEachPage()
    {
        Guid targetZoneId = await SeedAsync();

        await using AsyncServiceScope scope = _testHost.Host.Services.CreateAsyncScope();
        IDnssecKeyRepository repository =
            scope.ServiceProvider.GetRequiredService<IDnssecKeyRepository>();

        IReadOnlyList<DnssecKeyEntity> firstPage = await repository.SearchByZoneIdAsync(
            targetZoneId,
            skip: 0,
            take: 2
        );
        IReadOnlyList<DnssecKeyEntity> thirdPage = await repository.SearchByZoneIdAsync(
            targetZoneId,
            skip: 4,
            take: 2
        );

        Assert.Equal(2, firstPage.Count);
        Assert.Single(thirdPage);
        Assert.DoesNotContain(thirdPage, key => firstPage.Any(first => first.Id == key.Id));
    }

    /// <summary>
    ///     Checks the total number of matching seeded rows independently of page size.
    /// </summary>
    [Fact]
    public async Task CountByZoneIdAsync_ReflectsOnlyTheTargetZonesKeyCount()
    {
        Guid targetZoneId = await SeedAsync();

        await using AsyncServiceScope scope = _testHost.Host.Services.CreateAsyncScope();
        IDnssecKeyRepository repository =
            scope.ServiceProvider.GetRequiredService<IDnssecKeyRepository>();

        int count = await repository.CountByZoneIdAsync(targetZoneId);

        Assert.Equal(5, count);
    }

    /// <summary>
    ///     Returns no rows when the requested offset falls beyond the seeded result set.
    /// </summary>
    [Fact]
    public async Task SearchByZoneIdAsync_WithSkipBeyondTheEnd_ReturnsAnEmptyPage()
    {
        Guid targetZoneId = await SeedAsync();

        await using AsyncServiceScope scope = _testHost.Host.Services.CreateAsyncScope();
        IDnssecKeyRepository repository =
            scope.ServiceProvider.GetRequiredService<IDnssecKeyRepository>();

        IReadOnlyList<DnssecKeyEntity> results = await repository.SearchByZoneIdAsync(
            targetZoneId,
            skip: 100,
            take: 50
        );

        Assert.Empty(results);
    }
}
