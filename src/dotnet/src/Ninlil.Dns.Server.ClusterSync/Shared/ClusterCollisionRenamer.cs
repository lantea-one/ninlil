using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Server.Core.ClusterSync;

// Define our namespace.
namespace Ninlil.Dns.Server.ClusterSync.Shared;

/// <summary>
///     Resolves unique-name collisions for the user and role sync appliers. The losing row
///     keeps its ID, credentials or permissions, and receives a name that identifies its
///     recorded origin and row ID.
/// </summary>
public static class ClusterCollisionRenamer
{
    private const int MaxNameLength = 256;

    /// <summary>
    ///     Builds a name with a node-only suffix for callers that identify the loser by node.
    ///     The sync appliers also include the row ID because one node can supply multiple losers.
    /// </summary>
    /// <param name="originalValue">The username or role name that collided.</param>
    /// <param name="loserNodeId">The recorded origin of the losing row, or its holding node.</param>
    /// <exception cref="ArgumentException">The node ID is empty.</exception>
    public static string BuildRenamedValue(string originalValue, Guid loserNodeId) =>
        BuildRenamedValue(originalValue, loserNodeId, null);

    private static string BuildRenamedValue(string originalValue, Guid loserNodeId, Guid? loserId)
    {
        if (loserNodeId == Guid.Empty)
            throw new ArgumentException("A conflict name requires a node ID.", nameof(loserNodeId));

        string suffix = loserId.HasValue
            ? $"-conflict-{loserNodeId:N}-{loserId:N}"
            : $"-conflict-{loserNodeId:N}";
        int prefixLength = Math.Min(originalValue.Length, MaxNameLength - suffix.Length);
        if (
            prefixLength < originalValue.Length
            && char.IsHighSurrogate(originalValue[prefixLength - 1])
        )
            prefixLength--;
        return originalValue[..prefixLength] + suffix;
    }

    /// <summary>
    ///     Chooses which distinct identity keeps a contested name and checks the generated
    ///     name before either applier writes. The receiver supplies its node ID for a local
    ///     row without a recorded origin, just as the sender does for the same row.
    /// </summary>
    internal static async Task<(
        bool IncomingWins,
        string RenamedValue,
        string Note
    )> ResolveAsync<TEntity>(
        TEntity holder,
        string holderName,
        Guid holdingNodeId,
        ClusterConfigSyncEnvelope incoming,
        Guid incomingId,
        string incomingName,
        Func<string, CancellationToken, Task<TEntity>> findByNormalizedName,
        CancellationToken stoppingToken
    )
        where TEntity : AuditableEntityBase
    {
        DateTimeOffset holderTimestamp = holder.GetLastModifiedUtc();
        Guid holderOrigin = holder.OriginatingNodeId ?? holdingNodeId;
        // Distinct rows from the same origin can have the same timestamp. Their immutable IDs
        // give both nodes a final comparison independent of which row arrived first.
        bool incomingWins =
            holderTimestamp == incoming.LastModifiedUtc
            && holderOrigin == incoming.OriginatingNodeId
                ? incomingId.CompareTo(holder.Id) > 0
                : ClusterSyncConflictResolver.IncomingWins(
                    holderTimestamp,
                    holderOrigin,
                    incoming.LastModifiedUtc,
                    incoming.OriginatingNodeId
                );

        string originalName = incomingWins ? holderName : incomingName;
        string renamedValue = BuildRenamedValue(
            originalName,
            incomingWins ? holderOrigin : incoming.OriginatingNodeId,
            incomingWins ? holder.Id : incomingId
        );
        TEntity occupant = await findByNormalizedName(
            renamedValue.ToUpperInvariant(),
            stoppingToken
        );
        // An incoming row can already hold its own conflict name during an update. A local
        // loser must move to a free name before the incoming row can take its place.
        if (occupant is not null && (incomingWins || occupant.Id != incomingId))
            throw new InvalidOperationException(
                $"The generated conflict name '{renamedValue}' is already held by {incoming.EntityType} '{occupant.Id}'. "
                    + "Free the generated name and send the change again."
            );

        string note = BuildConflictNote(
            originalName,
            incomingWins ? incoming.OriginatingNodeId : holderOrigin,
            incomingWins ? incoming.LastModifiedUtc : holderTimestamp
        );
        return (incomingWins, renamedValue, note);
    }

    /// <summary>Builds the explanation the API and console display for a renamed user or role.</summary>
    /// <param name="originalValue">The username or role name that collided.</param>
    /// <param name="conflictingNodeId">The origin used in the comparison for the winning row.</param>
    /// <param name="detectedAtUtc">The UTC timestamp used to describe the conflict.</param>
    public static string BuildConflictNote(
        string originalValue,
        Guid conflictingNodeId,
        DateTimeOffset detectedAtUtc
    ) =>
        $"Renamed from '{originalValue}' after a cluster name conflict. "
        + $"The identity with origin {conflictingNodeId:D} and timestamp {detectedAtUtc:u} keeps the name.";
}
