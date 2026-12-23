using MongoDB.Bson;
using MongoDB.Driver;

// Define our namespace.
namespace Ninlil.Dns.Data.MongoDb.Maintenance;

/// <summary>
///     Gives MongoDB lease documents a scope identifier, as the relational
///     <c>AddDhcpLeaseScopeId</c> migration does. Address allocation, DNS registration and
///     lease listings use <see cref="Ninlil.Dhcp.Data.Abstractions.Entity.LeaseEntity.ScopeId" />
///     to find a scope's leases.
///     <para>
///         At startup, the backfill selects only leases without a <c>ScopeId</c> field. It copies
///         the <c>_id</c> of the scope whose name matches the lease's <c>ScopeName</c>. It deletes
///         unmatched leases so a lookup for an empty identifier cannot return an orphan.
///     </para>
/// </summary>
public static class DhcpLeaseScopeIdBackfill
{
    /// <summary>
    ///     This method backfills every lease document that predates the scope identifier.
    /// </summary>
    /// <param name="context">The MongoDB context whose database should be backfilled.</param>
    /// <param name="stoppingToken">The token used to observe cancellation of the operation.</param>
    /// <returns>The number of lease documents that received an identifier or were deleted.</returns>
    public static async Task<int> RunAsync(
        NinlilDnsMongoContext context,
        CancellationToken stoppingToken = default
    )
    {
        // Raw BSON, so a missing field can be told apart from a present one.
        IMongoCollection<BsonDocument> leases = context.Database.GetCollection<BsonDocument>(
            context.Leases.CollectionNamespace.CollectionName
        );
        IMongoCollection<BsonDocument> scopes = context.Database.GetCollection<BsonDocument>(
            context.DhcpScopes.CollectionNamespace.CollectionName
        );

        FilterDefinition<BsonDocument> legacy = Builders<BsonDocument>.Filter.Exists(
            "ScopeId",
            false
        );

        if (await leases.CountDocumentsAsync(legacy, cancellationToken: stoppingToken) == 0)
            return 0;

        int changed = 0;
        List<BsonDocument> allScopes = await scopes
            .Find(FilterDefinition<BsonDocument>.Empty)
            .Project(Builders<BsonDocument>.Projection.Include("Name"))
            .ToListAsync(stoppingToken);

        foreach (BsonDocument scope in allScopes)
        {
            if (!scope.TryGetValue("Name", out BsonValue name) || !name.IsString)
                continue;

            // The scope's _id is copied as stored, so it has the Guid representation the class
            // maps read back.
            UpdateResult result = await leases.UpdateManyAsync(
                Builders<BsonDocument>.Filter.And(
                    legacy,
                    Builders<BsonDocument>.Filter.Eq("ScopeName", name)
                ),
                Builders<BsonDocument>.Update.Set("ScopeId", scope["_id"]),
                cancellationToken: stoppingToken
            );
            changed += (int)result.ModifiedCount;
        }

        DeleteResult orphans = await leases.DeleteManyAsync(legacy, stoppingToken);
        return changed + (int)orphans.DeletedCount;
    }
}
