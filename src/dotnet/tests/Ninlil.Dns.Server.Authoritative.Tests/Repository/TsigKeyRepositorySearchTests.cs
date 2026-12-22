using Microsoft.Extensions.DependencyInjection;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;

// Define our namespace.
namespace Ninlil.Dns.Server.Authoritative.Tests.Repository;

/// <summary>
///     This class tests the paging of <see cref="Ninlil.Dns.Data.EntityFrameworkCore.Repository.TsigKeyRepository" /> (<c>SearchAsync</c>, <c>CountAsync</c>) against a
///     temporary SQLite database (<see cref="RepositorySearchTestHost" />): the page is cut by the
///     database with <c>ORDER BY</c>/<c>OFFSET</c>/<c>LIMIT</c>, as <c>TsigKeysController</c>'s listing needs, rather
///     than in memory.
/// </summary>
public sealed class TsigKeyRepositorySearchTests : IAsyncLifetime
{
    private readonly RepositorySearchTestHost _testHost = new();

    /// <summary>Starts the repository fixture with an isolated SQLite database.</summary>
    public Task InitializeAsync() => _testHost.InitializeAsync();

    /// <summary>Disposes the repository fixture and removes its temporary store.</summary>
    public Task DisposeAsync() => _testHost.DisposeAsync().AsTask();

    /// <summary>
    ///     This method seeds five keys with names out of alphabetical creation
    ///     order, so a passing ordering assertion can only be explained by an <c>ORDER BY</c>
    ///     translated at the database, not by creation/insertion order already matching.
    /// </summary>
    private async Task SeedAsync()
    {
        await using AsyncServiceScope scope = _testHost.Host.Services.CreateAsyncScope();
        ITsigKeyRepository repository =
            scope.ServiceProvider.GetRequiredService<ITsigKeyRepository>();
        IUnitOfWork unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

        string[] namesInSeedOrder =
        [
            "delta-key",
            "bravo-key",
            "echo-key",
            "alpha-key",
            "charlie-key",
        ];

        foreach (string name in namesInSeedOrder)
            await repository.AddAsync(
                new TsigKeyEntity
                {
                    Id = Guid.NewGuid(),
                    CreatedAtUtc = DateTimeOffset.UtcNow,
                    Name = name,
                    AlgorithmName = "hmac-sha256.",
                    SecretEncrypted = "encrypted-secret",
                }
            );

        await unitOfWork.SaveChangesAsync();
    }

    /// <summary>Uses name to order the result independently of insert order.</summary>
    [Fact]
    public async Task SearchAsync_ReturnsEveryKeyOrderedByNameRegardlessOfSeedOrder()
    {
        await SeedAsync();

        await using AsyncServiceScope scope = _testHost.Host.Services.CreateAsyncScope();
        ITsigKeyRepository repository =
            scope.ServiceProvider.GetRequiredService<ITsigKeyRepository>();

        IReadOnlyList<TsigKeyEntity> results = await repository.SearchAsync(skip: 0, take: 50);

        Assert.Equal(5, results.Count);
        Assert.Equal(
            ["alpha-key", "bravo-key", "charlie-key", "delta-key", "echo-key"],
            [.. results.Select(key => key.Name)]
        );
    }

    /// <summary>
    ///     Checks that consecutive pages contain their expected ordered slices without sharing
    ///     rows.
    /// </summary>
    [Fact]
    public async Task SearchAsync_Paginated_ReturnsTheCorrectSliceForEachPage()
    {
        await SeedAsync();

        await using AsyncServiceScope scope = _testHost.Host.Services.CreateAsyncScope();
        ITsigKeyRepository repository =
            scope.ServiceProvider.GetRequiredService<ITsigKeyRepository>();

        IReadOnlyList<TsigKeyEntity> firstPage = await repository.SearchAsync(skip: 0, take: 2);
        IReadOnlyList<TsigKeyEntity> secondPage = await repository.SearchAsync(skip: 2, take: 2);
        IReadOnlyList<TsigKeyEntity> thirdPage = await repository.SearchAsync(skip: 4, take: 2);

        Assert.Equal(["alpha-key", "bravo-key"], [.. firstPage.Select(k => k.Name)]);
        Assert.Equal(["charlie-key", "delta-key"], [.. secondPage.Select(k => k.Name)]);
        Assert.Equal(["echo-key"], [.. thirdPage.Select(k => k.Name)]);

        Assert.DoesNotContain(secondPage, key => firstPage.Any(first => first.Id == key.Id));
        Assert.DoesNotContain(thirdPage, key => secondPage.Any(second => second.Id == key.Id));
    }

    /// <summary>
    ///     Checks the total number of matching seeded rows independently of page size.
    /// </summary>
    [Fact]
    public async Task CountAsync_ReflectsTheFullKeyCountRegardlessOfPageSize()
    {
        await SeedAsync();

        await using AsyncServiceScope scope = _testHost.Host.Services.CreateAsyncScope();
        ITsigKeyRepository repository =
            scope.ServiceProvider.GetRequiredService<ITsigKeyRepository>();

        int count = await repository.CountAsync();
        IReadOnlyList<TsigKeyEntity> onePage = await repository.SearchAsync(skip: 0, take: 2);

        Assert.Equal(5, count);
        Assert.Equal(2, onePage.Count);
    }

    /// <summary>
    ///     Returns no rows when the requested offset falls beyond the seeded result set.
    /// </summary>
    [Fact]
    public async Task SearchAsync_WithSkipBeyondTheEnd_ReturnsAnEmptyPage()
    {
        await SeedAsync();

        await using AsyncServiceScope scope = _testHost.Host.Services.CreateAsyncScope();
        ITsigKeyRepository repository =
            scope.ServiceProvider.GetRequiredService<ITsigKeyRepository>();

        IReadOnlyList<TsigKeyEntity> results = await repository.SearchAsync(skip: 100, take: 50);

        Assert.Empty(results);
    }
}
