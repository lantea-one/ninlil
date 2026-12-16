using Microsoft.Data.Sqlite;

// Define our namespace.
namespace Ninlil.Dns.Server.ClusterSync.Tests;

/// <summary>
/// Checks that disposing a cluster sync fixture leaves other tests' SQLite pools intact.
/// A temporary table identifies a pooled connection without racing two test threads.
/// </summary>
public sealed class ClusterSyncFixtureTests
{
    /// <summary>Each fixture may clear only the pool for its own temporary database.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Dispose_WithAnotherDatabasePooled_PreservesItsConnection(bool rewriteSubscriber)
    {
        string path = Path.Combine(Path.GetTempPath(), $"ninlil-pool-{Guid.NewGuid():N}.sqlite3");
        try
        {
            using SqliteConnection connection = new($"Data Source={path}");
            connection.Open();
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "CREATE TEMP TABLE marker (id INTEGER)";
            command.ExecuteNonQuery();
            connection.Close();

            IDisposable fixture = rewriteSubscriber
                ? new RewriteClusterSyncEventSubscriberTests()
                : new ClusterSyncTestHost(Guid.NewGuid());
            fixture.Dispose();

            connection.Open();
            command.CommandText = "SELECT count(*) FROM sqlite_temp_master WHERE name = 'marker'";
            Assert.Equal(1L, command.ExecuteScalar());
        }
        finally
        {
            TemporaryFiles.DeleteSqliteDatabase(path);
        }
    }
}
