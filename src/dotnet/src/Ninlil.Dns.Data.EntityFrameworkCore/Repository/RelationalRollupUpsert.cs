using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Ninlil.Dns.Data.Abstractions.Entity;

// Define our namespace.
namespace Ninlil.Dns.Data.EntityFrameworkCore.Repository;

/// <summary>Updates existing rollups in place and batches missing rows for insertion.</summary>
internal static class RelationalRollupUpsert
{
    /// <summary>Applies database-side updates and recovers the insert race on a unique rollup key.</summary>
    public static async Task WriteAsync<TEntity>(
        NinlilDnsContext context,
        IEnumerable<TEntity> rows,
        Func<NinlilDnsContext, TEntity, IQueryable<TEntity>> match,
        Func<IQueryable<TEntity>, TEntity, CancellationToken, Task<int>> update,
        CancellationToken stoppingToken
    )
        where TEntity : EntityBase
    {
        context.EnsureWritable("write statistics rollups");

        // The immediate telemetry writes must not save the caller's staged configuration changes.
        await using NinlilDnsContext writer = new(
            (DbContextOptions<NinlilDnsContext>)context.GetService<IDbContextOptions>()
        );
        foreach (TEntity[] batch in rows.Chunk(128))
        {
            List<TEntity> missing = [];
            foreach (TEntity row in batch)
                if (await update(match(writer, row), row, stoppingToken) == 0)
                    missing.Add(row);

            if (missing.Count == 0)
                continue;

            try
            {
                writer.AddRange(missing);
                await writer.SaveChangesAsync(stoppingToken);
            }
            catch (DbUpdateException error)
                when (UniqueConstraintViolation.IsUniqueViolation(error, out _))
            {
                // EF rolls back the failed insert batch. Retry each missing row so a writer
                // that wins one key race cannot prevent insertion of the other keys.
                writer.ChangeTracker.Clear();
                foreach (TEntity row in missing)
                {
                    try
                    {
                        writer.Add(row);
                        await writer.SaveChangesAsync(stoppingToken);
                    }
                    catch (DbUpdateException race)
                        when (UniqueConstraintViolation.IsUniqueViolation(race, out _))
                    {
                        writer.Entry(row).State = EntityState.Detached;
                        IQueryable<TEntity> existing = match(writer, row);
                        // MySQL can report changed rows only. An unchanged value can be a
                        // successful update when the row that blocked our insert still exists.
                        if (
                            await update(existing, row, stoppingToken) == 0
                            && !(
                                writer.Database.IsMySql() && await existing.AnyAsync(stoppingToken)
                            )
                        )
                            throw;
                    }
                    finally
                    {
                        writer.Entry(row).State = EntityState.Detached;
                    }
                }
            }
            finally
            {
                writer.ChangeTracker.Clear();
            }
        }
    }
}
