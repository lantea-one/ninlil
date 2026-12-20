using Microsoft.EntityFrameworkCore;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;

// Define our namespace.
namespace Ninlil.Dns.Data.EntityFrameworkCore.Repository;

/// <summary>Atomically acknowledges a client in relational storage.</summary>
public sealed class DnsClientAcknowledgement(
    NinlilDnsContext context,
    IEntityChangeNotifier notifier
) : IDnsClientAcknowledgement
{
    /// <inheritdoc />
    public async Task AcknowledgeAsync(Guid id, CancellationToken stoppingToken = default)
    {
        context.EnsureWritable("Acknowledging a client");
        DateTimeOffset now = DateTimeOffset.UtcNow;
        int updated = await context
            .DnsClients.Where(client => client.Id == id && !client.IsAcknowledged)
            .ExecuteUpdateAsync(
                setters =>
                    setters
                        .SetProperty(client => client.IsAcknowledged, true)
                        .SetProperty(client => client.UpdatedAtUtc, now),
                stoppingToken
            );
        if (updated > 0)
            notifier.NotifyChanged([typeof(DnsClientEntity)]);
    }
}
