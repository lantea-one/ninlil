// Define our namespace.
namespace Ninlil.Dns.Data.Abstractions.Repository;

/// <summary>Commits the acknowledgement flag for a client without replacing its other metadata.</summary>
public interface IDnsClientAcknowledgement
{
    /// <summary>Marks the given client acknowledged. A missing or already acknowledged client needs no write.</summary>
    Task AcknowledgeAsync(Guid id, CancellationToken stoppingToken = default);
}
