using Ninlil.Dns.Data.Abstractions.Repository;

// Define our namespace.
namespace Ninlil.Dns.Server.Notifications.Tests.Fakes;

/// <summary>
///     This class is an <see cref="IUnitOfWork" /> that saves nothing and counts
///     <see cref="SaveChangesAsync" /> calls. Writes to <see cref="FakeNotificationDeliveryRepository" />
///     change its in-memory list and entities directly, so there is nothing to commit.
/// </summary>
public sealed class FakeUnitOfWork : IUnitOfWork
{
    /// <summary>Reports how many persistence calls the fixture receives.</summary>
    public int SaveChangesCallCount { get; private set; }

    /// <summary>Records the save so tests can verify when the service persists state.</summary>
    public Task<int> SaveChangesAsync(CancellationToken stoppingToken = default)
    {
        SaveChangesCallCount++;
        return Task.FromResult(0);
    }
}
