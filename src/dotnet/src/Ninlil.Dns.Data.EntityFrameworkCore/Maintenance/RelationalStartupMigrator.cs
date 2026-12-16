using System.Diagnostics;
using System.Net.Sockets;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MySqlConnector;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Exceptions;
using Ninlil.Dns.Data.Abstractions.Options;
using Npgsql;

// Define our namespace.
namespace Ninlil.Dns.Data.EntityFrameworkCore.Maintenance;

/// <summary>
///     This class applies the pending EF Core migrations at startup and guards the database while
///     it does. <c>Program</c> calls <see cref="RunAsync" /> once, on the relational engines, in
///     place of a bare <c>MigrateAsync</c>. It stops startup with a
///     <see cref="DatabaseStartupRefusedException" /> in three cases: the history table holds
///     migrations this build does not know (a newer Ninlil upgraded the database, and running
///     older code on it is unsafe), a migration fails (the message says whether the database
///     was left unchanged), and the MySQL server has <c>read_only</c> set (see
///     <see cref="MySqlPrimaryCheck" />). An unreachable primary during the initial probes produces a
///     <see cref="DatabaseStartupUnavailableException" />, so the supervisor can retry.
/// </summary>
public static class RelationalStartupMigrator
{
    private const string SettingsPrefix = "NINLIL_STORAGE_MIGRATION_SAFETY_";

    /// <summary>
    ///     Resolves the primary startup context. MySQL version detection can open a connection
    ///     while DI constructs the context, before migration checks can run.
    /// </summary>
    /// <param name="services">The scoped services for the startup migration.</param>
    /// <param name="engine">The configured storage engine.</param>
    /// <returns>The context used by <see cref="RunAsync" />.</returns>
    /// <exception cref="DatabaseStartupUnavailableException">MySQL could not be reached.</exception>
    public static NinlilDnsContext ResolveStartupContext(
        IServiceProvider services,
        StorageEngineEnum engine
    )
    {
        try
        {
            return services.GetRequiredService<NinlilDnsContext>();
        }
        catch (MySqlException exception)
            when (engine == StorageEngineEnum.MySql && IsConnectionFailure(exception))
        {
            throw new DatabaseStartupUnavailableException(engine);
        }
    }

    /// <summary>
    ///     This method restores the snapshot named in the settings (if any), checks the database
    ///     against the migrations this build knows, takes a snapshot when migrations are pending
    ///     on a database that holds data, and applies the pending migrations.
    /// </summary>
    /// <param name="context">The context whose database is migrated.</param>
    /// <param name="storageOptions">
    ///     The storage settings; the engine decides how a failure is read and how a snapshot is
    ///     taken, and <see cref="StorageOptions.MigrationSafety" /> holds the snapshot settings.
    /// </param>
    /// <param name="logger">The logger for progress messages.</param>
    /// <param name="stoppingToken">The token that cancels the work.</param>
    /// <exception cref="DatabaseStartupRefusedException">
    ///     The database holds migrations this build does not know, an earlier attempt left a
    ///     failed-migration marker, a snapshot or restore could not be done, or applying
    ///     migrations failed.
    /// </exception>
    /// <exception cref="DatabaseStartupUnavailableException">
    ///     An initial connection check could not reach the database.
    /// </exception>
    /// <exception cref="Ninlil.Dns.Data.Abstractions.Routing.StorageReadOnlyException">
    ///     <paramref name="context" /> reads from a replica.
    /// </exception>
    public static async Task RunAsync(
        NinlilDnsContext context,
        StorageOptions storageOptions,
        ILogger logger,
        CancellationToken stoppingToken = default
    )
    {
        // Migrations, snapshots and restores run on the primary; a context built for a replica
        // would migrate or snapshot the wrong server.
        context.EnsureWritable("The startup migration");
        try
        {
            await EnsureMySqlPrimaryWritableAsync(context, storageOptions, stoppingToken);
        }
        catch (MySqlException exception) when (IsConnectionFailure(exception))
        {
            throw new DatabaseStartupUnavailableException(StorageEngineEnum.MySql);
        }

        await ApplyMigrationsAsync(context, storageOptions, logger, stoppingToken);

        if (storageOptions.Engine == StorageEngineEnum.Sqlite)
            await TuneSqliteAsync(context, stoppingToken);
    }

    /// <summary>
    ///     This method refuses to start on a MySQL server that is read-only. MySqlConnector does
    ///     not detect it, so a multi-host primary string, or a failed-over cluster, can leave
    ///     Ninlil on a replica, where the first migration or save would fail with a confusing
    ///     error (see <see cref="MySqlPrimaryCheck" />). Other engines are not asked.
    /// </summary>
    private static async Task EnsureMySqlPrimaryWritableAsync(
        NinlilDnsContext context,
        StorageOptions storageOptions,
        CancellationToken stoppingToken
    )
    {
        if (storageOptions.Engine != StorageEngineEnum.MySql)
            return;

        if (
            !await MySqlPrimaryCheck.IsReadOnlyAsync(
                context.Database.GetConnectionString(),
                stoppingToken
            )
        )
            return;

        throw new DatabaseStartupRefusedException(
            "The MySQL server that Storage:ConnectionString reaches has read_only set "
                + "(@@global.read_only = 1), so it is a replica or a node that refuses writes, and "
                + "Ninlil needs a writable primary. Point Storage:ConnectionString at the primary, "
                + "or fix the failover so exactly one host is writable."
        );
    }

    /// <summary>
    ///     This method puts a SQLite database file into write-ahead-log mode and refreshes the
    ///     query planner's statistics. The journal mode is stored in the file, so a database that
    ///     was created another way (copied in, restored from a snapshot) is switched here on the
    ///     next start. WAL lets readers run during a write and, with the per-connection
    ///     <c>synchronous = NORMAL</c> setting, avoids an fsync per commit. An in-memory database
    ///     has no journal file and is left alone.
    /// </summary>
    private static async Task TuneSqliteAsync(
        NinlilDnsContext context,
        CancellationToken stoppingToken
    )
    {
        SqliteConnectionStringBuilder builder = new(context.Database.GetConnectionString());
        if (
            builder.Mode == SqliteOpenMode.Memory
            || builder.DataSource.Contains(":memory:", StringComparison.OrdinalIgnoreCase)
        )
            return;

        // The pragma returns the new mode as a row; the provider reads and discards it.
        await context.Database.ExecuteSqlRawAsync("PRAGMA journal_mode = WAL;", stoppingToken);
        // Gathers statistics for the tables whose indexes the planner has to choose between.
        await context.Database.ExecuteSqlRawAsync("PRAGMA optimize;", stoppingToken);
    }

    /// <summary>
    ///     This method does the guarded migration work <see cref="RunAsync" /> describes: restore,
    ///     checks, snapshot and apply.
    /// </summary>
    private static async Task ApplyMigrationsAsync(
        NinlilDnsContext context,
        StorageOptions storageOptions,
        ILogger logger,
        CancellationToken stoppingToken
    )
    {
        StorageMigrationSafetyOptions safety =
            storageOptions.MigrationSafety ?? new StorageMigrationSafetyOptions();
        IMigrationSnapshotStore store = MigrationSnapshotStores.Create(
            storageOptions.Engine,
            context
        );

        // A restore runs first so that nothing reads or changes the database before it.
        if (!string.IsNullOrWhiteSpace(safety.RestoreSnapshot))
            await RestoreAsync(
                store,
                storageOptions,
                safety.RestoreSnapshot.Trim(),
                logger,
                stoppingToken
            );

        List<string> known = [.. context.Database.GetMigrations()];

        List<string> applied;
        bool databaseMissing;
        try
        {
            (applied, databaseMissing) = await ReadAppliedMigrationsAsync(
                context,
                storageOptions,
                known,
                logger,
                stoppingToken
            );
        }
        catch (Exception exception) when (IsConnectionFailure(exception))
        {
            // No migration has started. Leave startup retryable without logging driver details.
            throw new DatabaseStartupUnavailableException(storageOptions.Engine);
        }

        // A newer version applied migrations this build has never heard of. Its schema may differ
        // in ways this build's queries do not expect, so this build must not run on it.
        List<string> unknown = [.. applied.Except(known, StringComparer.Ordinal)];
        if (unknown.Count > 0)
        {
            string restoreHint = "";
            MigrationSnapshotManifest newest =
                store == null ? null : (await store.ListAsync(stoppingToken)).LastOrDefault();
            if (newest != null)
                restoreHint = " " + store.DescribeRestore(newest);
            throw new DatabaseStartupRefusedException(
                "The database was upgraded by a newer Ninlil version (migrations it applied that "
                    + $"this version does not know: {string.Join(", ", unknown)}). Start that newer "
                    + "version, or restore a backup taken before the upgrade. This version will not "
                    + "start on it."
                    + restoreHint
            );
        }

        string target = known.Count == 0 ? null : known[^1];
        // A database with no migration history has no snapshots, and on a server engine it may
        // not exist yet, so its catalog cannot be read.
        MigrationSnapshotManifest failedMarker = await FindFailedMigrationAsync(
            applied.Count == 0 ? null : store,
            target,
            stoppingToken
        );
        if (failedMarker != null && !safety.RetryFailedMigration)
            throw new DatabaseStartupRefusedException(
                $"An earlier attempt to apply migration {target} failed on "
                    + $"{failedMarker.StatusUtc:u} and may have left the database partly migrated, "
                    + $"so this start is refused. The failure was: {failedMarker.Failure} "
                    + store.DescribeRestore(failedMarker)
                    + " To try the migration again on the database as it is, set "
                    + $"{SettingsPrefix}RETRY_FAILED_MIGRATION=true."
            );

        List<string> pending = [.. known.Except(applied, StringComparer.Ordinal)];
        if (pending.Count == 0)
            return;

        // A fresh database has nothing worth a snapshot.
        MigrationSnapshotManifest snapshot = null;
        bool reused = false;
        if (failedMarker != null)
        {
            snapshot = failedMarker;
            reused = true;
            logger.LogWarning(
                "Trying migration {Target} again after the failed attempt of {Time:u}; snapshot "
                    + "{Snapshot} of that attempt is kept.",
                target,
                failedMarker.StatusUtc,
                failedMarker.Id
            );
        }
        else if (applied.Count > 0)
        {
            snapshot = await TakeSnapshotAsync(
                store,
                safety,
                applied,
                target,
                logger,
                stoppingToken
            );
        }

        logger.LogInformation(
            "Applying {Count} pending database migration(s): {Migrations}.",
            pending.Count,
            string.Join(", ", pending)
        );

        try
        {
            // MigrateAsync probes the database and the history table before it creates them,
            // and each failed probe logs an Error: on PostgreSQL, ConnectionError for a missing
            // database and a failed SELECT for a missing history table. Creating both first
            // leaves it nothing to probe. The history table is created outside the migration
            // lock that MigrateAsync takes; two instances racing on one missing database end
            // the same way as without this step (one may be refused with exit code 78).
            if (databaseMissing)
            {
                await context.GetService<IRelationalDatabaseCreator>().CreateAsync(stoppingToken);
                context.GetService<IHistoryRepository>().CreateIfNotExists();
            }

            await context.Database.MigrateAsync(stoppingToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw await DescribeFailureAsync(
                context,
                storageOptions,
                store,
                applied,
                pending,
                snapshot,
                reused,
                exception,
                stoppingToken
            );
        }

        if (snapshot != null)
            await FinishSnapshotsAsync(store, safety, snapshot, logger, stoppingToken);
    }

    /// <summary>
    ///     This method returns the migration ids in the history table, with an empty list and
    ///     <c>true</c> when the database does not exist yet. On a server engine the first start
    ///     finds no database, and opening a connection to a missing database makes EF Core log
    ///     <c>RelationalEventId.ConnectionError</c> at Error before the provider turns the failure
    ///     into "no history". The event is not lowered globally because at runtime it reports a
    ///     failure. <c>IRelationalDatabaseCreator.ExistsAsync</c> opens its connection with
    ///     errors expected (EF Core logs at Debug), so asking it first avoids the Error lines.
    ///     Any other failure, such as an unreachable server, still throws from here. SQLite
    ///     opens its file directly because its existence check treats an inaccessible file
    ///     like a missing one.
    /// </summary>
    private static async Task<(
        List<string> Applied,
        bool DatabaseMissing
    )> ReadAppliedMigrationsAsync(
        NinlilDnsContext context,
        StorageOptions storageOptions,
        List<string> known,
        ILogger logger,
        CancellationToken stoppingToken
    )
    {
        if (storageOptions.Engine == StorageEngineEnum.Sqlite)
        {
            // Verify the first open separately so an inaccessible file cannot look like a
            // failed migration. EF creates the file here on a fresh, writable installation.
            IRelationalConnection connection = context.GetService<IRelationalConnection>();
            await connection.OpenAsync(stoppingToken, errorsExpected: true);
            try
            {
                return (
                    [.. await context.Database.GetAppliedMigrationsAsync(stoppingToken)],
                    false
                );
            }
            finally
            {
                await connection.CloseAsync();
            }
        }
        else
        {
            IRelationalDatabaseCreator creator = context.GetService<IRelationalDatabaseCreator>();
            if (!await creator.ExistsAsync(stoppingToken))
            {
                logger.LogInformation(
                    "The database {Database} does not exist yet; creating it and applying "
                        + "{Count} migrations.",
                    DatabaseName(context),
                    known.Count
                );
                return ([], true);
            }

            return ([.. await context.Database.GetAppliedMigrationsAsync(stoppingToken)], false);
        }
    }

    private static bool IsConnectionFailure(Exception exception) =>
        exception switch
        {
            // Server responses such as failed authentication or an invalid catalog belong
            // to the provider. PostgreSQL also explicitly reports that it is starting.
            PostgresException postgres => postgres.SqlState == PostgresErrorCodes.CannotConnectNow,
            NpgsqlException { InnerException: AggregateException aggregate } => aggregate
                .InnerExceptions
                .Count > 0
                && aggregate.InnerExceptions.All(failure =>
                    failure is NpgsqlException && IsConnectionFailure(failure)
                ),
            NpgsqlException => exception.InnerException
                is IOException
                    or SocketException
                    or TimeoutException,
            MySqlException mySql => mySql.ErrorCode is MySqlErrorCode.UnableToConnectToHost,
            // Native SNI can report OS error codes. When managed SNI cannot open a socket,
            // it can report a client-side fatal error with no SQL number or connection ID.
            SqlException { Number: 0, State: 0, Class: 20 } clientError =>
                clientError.ClientConnectionId == Guid.Empty,
            SqlException sqlServer => sqlServer.InnerException is SocketException
                || sqlServer.Number
                    is -2
                        or 2
                        or 53
                        or 258
                        or 10051
                        or 10060
                        or 10061
                        or 10065
                        or 11001,
            SqliteException sqlite => sqlite.SqliteErrorCode == 14, // SQLITE_CANTOPEN
            _ => false,
        };

    /// <summary>
    ///     This method returns the database name of the context's connection for log messages,
    ///     or an empty string when the connection has none.
    /// </summary>
    private static string DatabaseName(NinlilDnsContext context) =>
        context.Database.GetDbConnection().Database;

    /// <summary>
    ///     This method restores the snapshot with the given id, unless it was restored already.
    ///     A snapshot that is already restored is left alone with a warning, so a supervisor that
    ///     restarts the process with the setting still in place cannot restore twice over newer
    ///     data.
    /// </summary>
    private static async Task RestoreAsync(
        IMigrationSnapshotStore store,
        StorageOptions storageOptions,
        string id,
        ILogger logger,
        CancellationToken stoppingToken
    )
    {
        if (store == null)
            throw new DatabaseStartupRefusedException(
                $"{SettingsPrefix}RESTORE_SNAPSHOT is set to {id}, but snapshots are not available "
                    + $"for engine {storageOptions.Engine} with this connection. Remove the setting."
            );

        IReadOnlyList<MigrationSnapshotManifest> manifests = await store.ListAsync(stoppingToken);
        MigrationSnapshotManifest manifest = manifests.FirstOrDefault(candidate =>
            candidate.Id == id
        );
        if (manifest == null)
            throw new DatabaseStartupRefusedException(
                $"There is no snapshot {id} to restore. Snapshots of this database: "
                    + (
                        manifests.Count == 0
                            ? "none"
                            : string.Join(", ", manifests.Select(m => m.Id))
                    )
                    + $". Correct or remove {SettingsPrefix}RESTORE_SNAPSHOT."
            );

        if (manifest.Status == MigrationSnapshotStatusEnum.Restored)
        {
            logger.LogWarning(
                "Snapshot {Snapshot} was already restored at {Time:u}; it is not restored again. "
                    + "Remove the setting {Setting}.",
                id,
                manifest.StatusUtc,
                SettingsPrefix + "RESTORE_SNAPSHOT"
            );
            return;
        }

        if (manifest.Engine != storageOptions.Engine.ToString())
            throw new DatabaseStartupRefusedException(
                $"Snapshot {id} was taken from a {manifest.Engine} database and cannot be restored "
                    + $"into a {storageOptions.Engine} database."
            );

        logger.LogWarning("Restoring the database from snapshot {Snapshot}.", id);
        try
        {
            await store.RestoreAsync(manifest, stoppingToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw new DatabaseStartupRefusedException(
                $"Restoring snapshot {id} failed: {exception.Message} The database may be partly "
                    + "restored; start again with the same setting to repeat the restore.",
                exception
            );
        }

        logger.LogWarning(
            "Snapshot {Snapshot} is restored. Remove the setting {Setting} before the next start.",
            id,
            SettingsPrefix + "RESTORE_SNAPSHOT"
        );
    }

    /// <summary>
    ///     This method returns the failed-migration marker: the newest snapshot of this database
    ///     with status Failed whose target is this build's last migration, or null.
    /// </summary>
    private static async Task<MigrationSnapshotManifest> FindFailedMigrationAsync(
        IMigrationSnapshotStore store,
        string target,
        CancellationToken stoppingToken
    )
    {
        if (store == null || target == null)
            return null;

        return (await store.ListAsync(stoppingToken)).LastOrDefault(manifest =>
            manifest.Status == MigrationSnapshotStatusEnum.Failed
            && manifest.TargetMigration == target
        );
    }

    /// <summary>
    ///     This method takes the snapshot before the migration, or returns null when the settings
    ///     or the engine say none is taken. A snapshot that cannot be taken stops the start
    ///     rather than migrating without a safety net.
    /// </summary>
    private static async Task<MigrationSnapshotManifest> TakeSnapshotAsync(
        IMigrationSnapshotStore store,
        StorageMigrationSafetyOptions safety,
        List<string> applied,
        string target,
        ILogger logger,
        CancellationToken stoppingToken
    )
    {
        if (!safety.TakeSnapshot)
        {
            logger.LogWarning(
                "{Setting} is false: the pending migrations are applied without a snapshot, so a "
                    + "failure cannot be undone from one.",
                SettingsPrefix + "TAKE_SNAPSHOT"
            );
            return null;
        }

        if (store == null)
        {
            logger.LogInformation(
                "No migration snapshot is taken: this storage engine or connection has no "
                    + "snapshot support."
            );
            return null;
        }

        Stopwatch watch = Stopwatch.StartNew();
        MigrationSnapshotManifest manifest;
        try
        {
            manifest = await store.CreateAsync(applied, target, stoppingToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw new DatabaseStartupRefusedException(
                $"The snapshot before the migration could not be taken: {exception.Message} The "
                    + "database is unchanged. Fix the cause (disk space, permissions) and start "
                    + $"again, or set {SettingsPrefix}TAKE_SNAPSHOT=false to migrate without a "
                    + "snapshot.",
                exception
            );
        }

        logger.LogInformation(
            "Took migration snapshot {Snapshot} at {Location}: {Tables} tables, {Rows} rows, "
                + "{Milliseconds} ms.",
            manifest.Id,
            manifest.Location,
            manifest.Tables.Count,
            manifest.Tables.Sum(table => table.Rows),
            watch.ElapsedMilliseconds
        );
        return manifest;
    }

    /// <summary>
    ///     This method marks the snapshot Succeeded after a good migration and applies the
    ///     retention rule. Older Failed and Pending snapshots become Superseded; then only the
    ///     newest SnapshotsToKeep finished snapshots stay. A problem here is logged, never
    ///     thrown: the database is already migrated.
    /// </summary>
    private static async Task FinishSnapshotsAsync(
        IMigrationSnapshotStore store,
        StorageMigrationSafetyOptions safety,
        MigrationSnapshotManifest snapshot,
        ILogger logger,
        CancellationToken stoppingToken
    )
    {
        try
        {
            await store.SetStatusAsync(
                snapshot,
                MigrationSnapshotStatusEnum.Succeeded,
                null,
                stoppingToken
            );

            List<MigrationSnapshotManifest> all = [.. await store.ListAsync(stoppingToken)];
            foreach (
                MigrationSnapshotManifest older in all.Where(manifest =>
                    manifest.Status
                        is MigrationSnapshotStatusEnum.Failed
                            or MigrationSnapshotStatusEnum.Pending
                )
            )
                await store.SetStatusAsync(
                    older,
                    MigrationSnapshotStatusEnum.Superseded,
                    older.Failure,
                    stoppingToken
                );

            int keep = Math.Max(1, safety.SnapshotsToKeep);
            List<MigrationSnapshotManifest> finished =
            [
                .. all.Where(manifest =>
                    manifest.Status
                        is MigrationSnapshotStatusEnum.Succeeded
                            or MigrationSnapshotStatusEnum.Restored
                            or MigrationSnapshotStatusEnum.Superseded
                ),
            ];
            foreach (
                MigrationSnapshotManifest old in finished.Take(Math.Max(0, finished.Count - keep))
            )
            {
                await store.DeleteAsync(old, stoppingToken);
                logger.LogInformation("Deleted old migration snapshot {Snapshot}.", old.Id);
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(
                exception,
                "The migration succeeded, but the snapshot housekeeping failed."
            );
        }
    }

    /// <summary>
    ///     This method reads the state after a failed <c>MigrateAsync</c> and builds the refusal.
    ///     The failure counts as rolled back when the engine's DDL is transactional and the
    ///     applied list is unchanged. SQLite, PostgreSQL and SQL Server run the batch in one
    ///     transaction. MySQL commits every DDL statement on its own, so a failed batch can leave
    ///     a half-applied schema even when the history shows nothing new; it is never reported as
    ///     rolled back.
    /// </summary>
    private static async Task<DatabaseStartupRefusedException> DescribeFailureAsync(
        NinlilDnsContext context,
        StorageOptions storageOptions,
        IMigrationSnapshotStore store,
        List<string> appliedBefore,
        List<string> pending,
        MigrationSnapshotManifest snapshot,
        bool snapshotReused,
        Exception cause,
        CancellationToken stoppingToken
    )
    {
        bool rolledBack = false;
        if (storageOptions.Engine != StorageEngineEnum.MySql)
        {
            try
            {
                context.ChangeTracker.Clear();
                List<string> appliedNow =
                [
                    .. await context.Database.GetAppliedMigrationsAsync(stoppingToken),
                ];
                rolledBack = appliedNow.SequenceEqual(appliedBefore, StringComparer.Ordinal);
            }
            catch (Exception)
            {
                // The state cannot be read, so it cannot be promised unchanged.
            }
        }

        string range = pending.Count == 1 ? pending[0] : $"{pending[0]}..{pending[^1]}";

        if (rolledBack && !snapshotReused)
        {
            // The snapshot equals the database, so it is of no use.
            if (snapshot != null)
                await store.DeleteAsync(snapshot, stoppingToken);
            return new DatabaseStartupRefusedException(
                $"Applying migrations {range} failed and was rolled back; the database is "
                    + $"unchanged. Cause: {cause.Message} Fix the cause and start again, or start "
                    + "the previous version.",
                cause
            );
        }

        string appliedText = appliedBefore.Count == 0 ? "none" : string.Join(", ", appliedBefore);
        if (snapshot == null)
            return new DatabaseStartupRefusedException(
                $"Applying migrations {range} failed and was not rolled back; the database may be "
                    + $"partly migrated. Migrations applied before the attempt: {appliedText}. Cause: "
                    + $"{cause.Message} No snapshot was taken. Restore a backup taken before the "
                    + "upgrade, or start the previous version on a restored copy.",
                cause
            );

        await store.SetStatusAsync(
            snapshot,
            MigrationSnapshotStatusEnum.Failed,
            cause.Message,
            stoppingToken
        );
        return new DatabaseStartupRefusedException(
            $"Applying migrations {range} failed"
                + (
                    rolledBack
                        ? " and was rolled back"
                        : " and was not rolled back; the database may be partly migrated"
                )
                + $". Migrations applied before the attempt: {appliedText}. Cause: {cause.Message} "
                + store.DescribeRestore(snapshot)
                + " Until it is restored this version refuses to start; to try again on the "
                + $"database as it is, set {SettingsPrefix}RETRY_FAILED_MIGRATION=true.",
            cause
        );
    }
}
