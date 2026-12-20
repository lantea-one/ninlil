using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Repository;

// Define our namespace.
namespace Ninlil.Dns.Data.EntityFrameworkCore.Repository;

/// <summary>Deletes an expired discovery and its registry links in one relational transaction.</summary>
public sealed class DiscoveredClientPruner(NinlilDnsContext context) : IDiscoveredClientPruner
{
    /// <inheritdoc />
    public async Task<bool> TryDeleteAsync(
        Guid id,
        DateTimeOffset cutoffUtc,
        CancellationToken stoppingToken = default
    )
    {
        context.EnsureWritable("Pruning a discovered client");
        await using IDbContextTransaction transaction =
            await context.Database.BeginTransactionAsync(
                IsolationLevel.Serializable,
                stoppingToken
            );
        // Acknowledgement or a new sighting can win the race after the sweep selects its page.
        int deleted = await context
            .DnsClients.Where(client =>
                client.Id == id
                && client.Origin == DnsClientOriginEnum.Discovered
                && !client.IsAcknowledged
                && context.DnsClientAddresses.Any(address =>
                    address.ClientId == client.Id && address.LastSeenUtc != null
                )
                && !context.DnsClientAddresses.Any(address =>
                    address.ClientId == client.Id && address.LastSeenUtc >= cutoffUtc
                )
            )
            .ExecuteDeleteAsync(stoppingToken);
        if (deleted == 0)
            return false;

        await context
            .DnsClientAddresses.Where(address => address.ClientId == id)
            .ExecuteDeleteAsync(stoppingToken);
        await context
            .DnsClientSchedules.Where(schedule => schedule.ClientId == id)
            .ExecuteDeleteAsync(stoppingToken);
        await context
            .DnsClientListAssignments.Where(assignment => assignment.ClientId == id)
            .ExecuteDeleteAsync(stoppingToken);
        await context
            .DnsRewrites.Where(rewrite => rewrite.ClientId == id)
            .ExecuteDeleteAsync(stoppingToken);
        await transaction.CommitAsync(stoppingToken);
        return true;
    }
}
