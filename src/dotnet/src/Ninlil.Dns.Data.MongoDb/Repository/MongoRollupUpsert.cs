using MongoDB.Driver;

// Define our namespace.
namespace Ninlil.Dns.Data.MongoDb.Repository;

/// <summary>Writes bounded unordered batches of rollups and recovers concurrent upserts.</summary>
internal static class MongoRollupUpsert
{
    /// <summary>Retries only the updates that lost a unique-key race on insertion.</summary>
    public static async Task WriteAsync<TEntity>(
        IMongoCollection<TEntity> collection,
        IEnumerable<UpdateOneModel<TEntity>> rows,
        CancellationToken stoppingToken
    )
    {
        BulkWriteOptions unordered = new() { IsOrdered = false };
        foreach (UpdateOneModel<TEntity>[] batch in rows.Chunk(256))
        {
            try
            {
                await collection.BulkWriteAsync(batch, unordered, stoppingToken);
            }
            catch (MongoBulkWriteException<TEntity> race)
                when (race.WriteConcernError is null
                    && race.UnprocessedRequests.Count == 0
                    && race.WriteErrors.Count > 0
                    && race.WriteErrors.All(error =>
                        error.Category == ServerErrorCategory.DuplicateKey
                    )
                )
            {
                // Successful increments in an unordered batch already took effect.
                UpdateOneModel<TEntity>[] retry = race
                    .WriteErrors.Select(error => batch[error.Index])
                    .ToArray();
                foreach (UpdateOneModel<TEntity> row in retry)
                    row.IsUpsert = false;
                BulkWriteResult<TEntity> result = await collection.BulkWriteAsync(
                    retry,
                    unordered,
                    stoppingToken
                );
                if (result.MatchedCount != retry.Length)
                    throw;
            }
        }
    }
}
