using Microsoft.Extensions.DependencyInjection;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;

// Define our namespace.
namespace Ninlil.Dns.Server.Authoritative.Tests.Repository;

/// <summary>
///     This class tests the paging of <see cref="Ninlil.Dns.Data.EntityFrameworkCore.Repository.RoleRepository" /> (<c>SearchAsync</c>, <c>CountAsync</c>) against a
///     temporary SQLite database (<see cref="RepositorySearchTestHost" />): the page is cut by the
///     database with <c>ORDER BY</c>/<c>OFFSET</c>/<c>LIMIT</c>, as <c>RolesController</c>'s listing needs, rather
///     than in memory. Like
///     <see cref="UserRepositorySearchTests" />, it tests the repository directly rather than
///     through Identity.
/// </summary>
public sealed class RoleRepositorySearchTests : IAsyncLifetime
{
    private readonly RepositorySearchTestHost _testHost = new();

    /// <summary>Starts the repository fixture with an isolated SQLite database.</summary>
    public Task InitializeAsync() => _testHost.InitializeAsync();

    /// <summary>Disposes the repository fixture and removes its temporary store.</summary>
    public Task DisposeAsync() => _testHost.DisposeAsync().AsTask();

    /// <summary>
    ///     This method seeds five roles with names out of alphabetical creation
    ///     order, so a passing ordering assertion can only be explained by an <c>ORDER BY</c>
    ///     translated at the database, not by creation/insertion order already matching.
    /// </summary>
    private async Task SeedAsync()
    {
        await using AsyncServiceScope scope = _testHost.Host.Services.CreateAsyncScope();
        IRoleRepository repository = scope.ServiceProvider.GetRequiredService<IRoleRepository>();
        IUnitOfWork unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

        string[] namesInSeedOrder =
        [
            "delta-role",
            "bravo-role",
            "echo-role",
            "alpha-role",
            "charlie-role",
        ];

        foreach (string name in namesInSeedOrder)
            await repository.AddAsync(
                new RoleEntity
                {
                    Id = Guid.NewGuid(),
                    CreatedAtUtc = DateTimeOffset.UtcNow,
                    Name = name,
                    NormalizedName = name.ToUpperInvariant(),
                }
            );

        await unitOfWork.SaveChangesAsync();
    }

    /// <summary>Uses name to order the result independently of insert order.</summary>
    [Fact]
    public async Task SearchAsync_ReturnsEveryRoleOrderedByNameRegardlessOfSeedOrder()
    {
        await SeedAsync();

        await using AsyncServiceScope scope = _testHost.Host.Services.CreateAsyncScope();
        IRoleRepository repository = scope.ServiceProvider.GetRequiredService<IRoleRepository>();

        IReadOnlyList<RoleEntity> results = await repository.SearchAsync(skip: 0, take: 50);

        Assert.Equal(5, results.Count);
        Assert.Equal(
            ["alpha-role", "bravo-role", "charlie-role", "delta-role", "echo-role"],
            [.. results.Select(role => role.Name)]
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
        IRoleRepository repository = scope.ServiceProvider.GetRequiredService<IRoleRepository>();

        // Page size 2 over 5 roles: page 0 gets alpha/bravo, page 1 gets charlie/delta, page 2
        // gets only echo (the final, partial page) -- proving skip/take are applied at
        // the database, not merely accepted and ignored.
        IReadOnlyList<RoleEntity> firstPage = await repository.SearchAsync(skip: 0, take: 2);
        IReadOnlyList<RoleEntity> secondPage = await repository.SearchAsync(skip: 2, take: 2);
        IReadOnlyList<RoleEntity> thirdPage = await repository.SearchAsync(skip: 4, take: 2);

        Assert.Equal(["alpha-role", "bravo-role"], [.. firstPage.Select(r => r.Name)]);
        Assert.Equal(["charlie-role", "delta-role"], [.. secondPage.Select(r => r.Name)]);
        Assert.Equal(["echo-role"], [.. thirdPage.Select(r => r.Name)]);

        // No two pages ever overlap.
        Assert.DoesNotContain(secondPage, role => firstPage.Any(first => first.Id == role.Id));
        Assert.DoesNotContain(thirdPage, role => secondPage.Any(second => second.Id == role.Id));
    }

    /// <summary>
    ///     Checks the total number of matching seeded rows independently of page size.
    /// </summary>
    [Fact]
    public async Task CountAsync_ReflectsTheFullRoleCountRegardlessOfPageSize()
    {
        await SeedAsync();

        await using AsyncServiceScope scope = _testHost.Host.Services.CreateAsyncScope();
        IRoleRepository repository = scope.ServiceProvider.GetRequiredService<IRoleRepository>();

        int count = await repository.CountAsync();
        IReadOnlyList<RoleEntity> onePage = await repository.SearchAsync(skip: 0, take: 2);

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
        IRoleRepository repository = scope.ServiceProvider.GetRequiredService<IRoleRepository>();

        IReadOnlyList<RoleEntity> results = await repository.SearchAsync(skip: 100, take: 50);

        Assert.Empty(results);
    }
}
