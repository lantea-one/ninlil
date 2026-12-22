using Microsoft.Extensions.DependencyInjection;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;

// Define our namespace.
namespace Ninlil.Dns.Server.Authoritative.Tests.Repository;

/// <summary>
///     This class tests the paging of <see cref="Ninlil.Dns.Data.EntityFrameworkCore.Repository.NotificationChannelRepository" /> (<c>SearchAsync</c>, <c>CountAsync</c>) against a
///     temporary SQLite database (<see cref="RepositorySearchTestHost" />): the page is cut by the
///     database with <c>ORDER BY</c>/<c>OFFSET</c>/<c>LIMIT</c>, as <c>NotificationChannelsController</c>'s listing needs, rather
///     than in memory. This pages the
///     channels themselves, not their delivery attempts.
/// </summary>
public sealed class NotificationChannelRepositorySearchTests : IAsyncLifetime
{
    private readonly RepositorySearchTestHost _testHost = new();

    /// <summary>Starts the repository fixture with an isolated SQLite database.</summary>
    public Task InitializeAsync() => _testHost.InitializeAsync();

    /// <summary>Disposes the repository fixture and removes its temporary store.</summary>
    public Task DisposeAsync() => _testHost.DisposeAsync().AsTask();

    /// <summary>
    ///     This method seeds five channels with names out of alphabetical
    ///     creation order, so a passing ordering assertion can only be explained by a real
    ///     <c>ORDER BY</c> translated at the database, not by creation/insertion order happening
    ///     to already match.
    /// </summary>
    private async Task SeedAsync()
    {
        await using AsyncServiceScope scope = _testHost.Host.Services.CreateAsyncScope();
        INotificationChannelRepository repository =
            scope.ServiceProvider.GetRequiredService<INotificationChannelRepository>();
        IUnitOfWork unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

        string[] namesInSeedOrder =
        [
            "delta-channel",
            "bravo-channel",
            "echo-channel",
            "alpha-channel",
            "charlie-channel",
        ];

        foreach (string name in namesInSeedOrder)
            await repository.AddAsync(
                new NotificationChannelEntity
                {
                    Id = Guid.NewGuid(),
                    CreatedAtUtc = DateTimeOffset.UtcNow,
                    Name = name,
                    TargetUrl = "https://example.com/webhook",
                    EventTypeNames = ["DnsZoneChanged"],
                }
            );

        await unitOfWork.SaveChangesAsync();
    }

    /// <summary>Uses name to order the result independently of insert order.</summary>
    [Fact]
    public async Task SearchAsync_ReturnsEveryChannelOrderedByNameRegardlessOfSeedOrder()
    {
        await SeedAsync();

        await using AsyncServiceScope scope = _testHost.Host.Services.CreateAsyncScope();
        INotificationChannelRepository repository =
            scope.ServiceProvider.GetRequiredService<INotificationChannelRepository>();

        IReadOnlyList<NotificationChannelEntity> results = await repository.SearchAsync(
            skip: 0,
            take: 50
        );

        Assert.Equal(5, results.Count);
        Assert.Equal(
            ["alpha-channel", "bravo-channel", "charlie-channel", "delta-channel", "echo-channel"],
            [.. results.Select(channel => channel.Name)]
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
        INotificationChannelRepository repository =
            scope.ServiceProvider.GetRequiredService<INotificationChannelRepository>();

        IReadOnlyList<NotificationChannelEntity> firstPage = await repository.SearchAsync(
            skip: 0,
            take: 2
        );
        IReadOnlyList<NotificationChannelEntity> thirdPage = await repository.SearchAsync(
            skip: 4,
            take: 2
        );

        Assert.Equal(["alpha-channel", "bravo-channel"], [.. firstPage.Select(s => s.Name)]);
        Assert.Equal(["echo-channel"], [.. thirdPage.Select(s => s.Name)]);
        Assert.DoesNotContain(thirdPage, channel => firstPage.Any(first => first.Id == channel.Id));
    }

    /// <summary>
    ///     Checks the total number of matching seeded rows independently of page size.
    /// </summary>
    [Fact]
    public async Task CountAsync_ReflectsTheFullChannelCountRegardlessOfPageSize()
    {
        await SeedAsync();

        await using AsyncServiceScope scope = _testHost.Host.Services.CreateAsyncScope();
        INotificationChannelRepository repository =
            scope.ServiceProvider.GetRequiredService<INotificationChannelRepository>();

        int count = await repository.CountAsync();
        IReadOnlyList<NotificationChannelEntity> onePage = await repository.SearchAsync(
            skip: 0,
            take: 2
        );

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
        INotificationChannelRepository repository =
            scope.ServiceProvider.GetRequiredService<INotificationChannelRepository>();

        IReadOnlyList<NotificationChannelEntity> results = await repository.SearchAsync(
            skip: 100,
            take: 50
        );

        Assert.Empty(results);
    }
}
