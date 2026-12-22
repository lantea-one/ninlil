using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Data.Abstractions.Routing;
using Ninlil.Dns.Data.EntityFrameworkCore;
using Ninlil.Dns.Data.EntityFrameworkCore.Extension;

// Define our namespace.
namespace Ninlil.Dns.Data.Tests;

/// <summary>
///     These tests cover read-your-own-writes without a database server: the sticky window in
///     <see cref="StorageReadRouter" /> (on a clock the test moves), the per-scope
///     <see cref="StoragePrincipal" />, and the relational save interceptor that reports a write to
///     the principal of the scope that made it (on a SQLite file). The tests against real replicas
///     are in <c>Ninlil.Dns.Data.Integration.Tests</c>.
/// </summary>
public sealed class ReadYourOwnWritesTests
{
    private static readonly TimeSpan Window = TimeSpan.FromSeconds(10);

    private static StorageReadRouter EligibleRouter(ManualTimeProvider clock)
    {
        StorageReadRouter router = new(true, Window, clock);
        router.EnableWithAnEligibleReplica();
        return router;
    }

    private static bool Reads(StorageReadRouter router, string principalKey)
    {
        StorageReadIntent intent = new();
        intent.Set(StorageReadTargetEnum.Replica);
        return intent.ResolveUseReplica(router, principalKey);
    }

    /// <summary>
    ///     A principal that records a write reads from the primary during the configured window.
    /// </summary>
    [Fact]
    public void UseReplica_ForAPrincipalThatJustWrote_ReturnsFalse()
    {
        ManualTimeProvider clock = new();
        StorageReadRouter router = EligibleRouter(clock);

        router.RecordWrite("user:a");

        Assert.False(Reads(router, "user:a"));
    }

    /// <summary>
    ///     The writer's window does not pin other principals or an unkeyed read to the primary.
    /// </summary>
    [Fact]
    public void UseReplica_ForAnotherPrincipalOrNone_ReturnsTrue()
    {
        ManualTimeProvider clock = new();
        StorageReadRouter router = EligibleRouter(clock);

        router.RecordWrite("user:a");

        Assert.True(Reads(router, "user:b"));
        Assert.True(Reads(router, null));
    }

    /// <summary>
    ///     The manual clock checks both sides of the expiry boundary without waiting in real time.
    /// </summary>
    [Fact]
    public void UseReplica_JustBeforeTheWindowEnds_ReturnsFalseAndAfterItTrue()
    {
        ManualTimeProvider clock = new();
        StorageReadRouter router = EligibleRouter(clock);
        router.RecordWrite("user:a");

        clock.Advance(Window - TimeSpan.FromMilliseconds(1));
        Assert.False(Reads(router, "user:a"));

        clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.True(Reads(router, "user:a"));
    }

    /// <summary>
    ///     A subsequent write keeps the principal on the primary beyond the original deadline.
    /// </summary>
    [Fact]
    public void RecordWrite_AgainInsideTheWindow_StartsTheWindowAgain()
    {
        ManualTimeProvider clock = new();
        StorageReadRouter router = EligibleRouter(clock);
        router.RecordWrite("user:a");

        clock.Advance(TimeSpan.FromSeconds(8));
        router.RecordWrite("user:a");
        clock.Advance(TimeSpan.FromSeconds(8));

        Assert.False(Reads(router, "user:a"));
    }

    /// <summary>
    ///     A zero-length window does not retain principal keys or restrict replica reads.
    /// </summary>
    [Fact]
    public void UseReplica_WithAZeroWindow_IgnoresWrites()
    {
        StorageReadRouter router = new(true, TimeSpan.Zero);
        router.EnableWithAnEligibleReplica();

        router.RecordWrite("user:a");

        Assert.True(Reads(router, "user:a"));
        Assert.Equal(0, router.RememberedPrincipals);
    }

    /// <summary>
    ///     Periodic eviction bounds the remembered keys while the newest writes remain pinned.
    /// </summary>
    [Fact]
    public void RecordWrite_ForManyPrincipals_DropsTheExpiredOnes()
    {
        ManualTimeProvider clock = new();
        StorageReadRouter router = EligibleRouter(clock);

        for (int index = 0; index < 400; index++)
            router.RecordWrite($"user:old{index}");

        clock.Advance(Window + TimeSpan.FromSeconds(1));
        for (int index = 0; index < 400; index++)
            router.RecordWrite($"user:new{index}");

        // The purge ran once the map was large; the 400 expired entries are gone.
        Assert.True(router.RememberedPrincipals <= 400 + 256);
        Assert.True(Reads(router, "user:old0"));
        Assert.False(Reads(router, "user:new399"));
    }

    /// <summary>
    ///     An otherwise eligible replica read counts toward primary traffic while its principal is
    ///     pinned.
    /// </summary>
    [Fact]
    public void UseReplica_ForAStickyPrincipal_CountsAPrimaryRead()
    {
        ManualTimeProvider clock = new();
        StorageReadRouter router = EligibleRouter(clock);
        router.RecordWrite("user:a");

        Reads(router, "user:a");

        Assert.Equal(1, router.ReadsToPrimary);
        Assert.Equal(0, router.ReadsToReplica);
    }

    /// <summary>
    ///     An unkeyed reader still records that it wrote in the scope without allocating a router
    ///     entry.
    /// </summary>
    [Fact]
    public void ReportWrite_WithoutAKey_RecordsNothing()
    {
        ManualTimeProvider clock = new();
        StorageReadRouter router = EligibleRouter(clock);
        StoragePrincipal principal = new(router);

        principal.ReportWrite();

        Assert.True(principal.HasWritten);
        Assert.Equal(0, router.RememberedPrincipals);
    }

    /// <summary>
    ///     Restamping an existing write extends the period in which its principal reads from the
    ///     primary.
    /// </summary>
    [Fact]
    public void Restamp_AfterAWrite_StartsTheWindowAgain()
    {
        ManualTimeProvider clock = new();
        StorageReadRouter router = EligibleRouter(clock);
        StoragePrincipal principal = new(router);
        principal.Set(StoragePrincipal.KeyForUser(Guid.NewGuid()));
        principal.ReportWrite();

        clock.Advance(TimeSpan.FromSeconds(8));
        principal.Restamp();
        clock.Advance(TimeSpan.FromSeconds(8));

        Assert.False(Reads(router, principal.Key));
    }

    /// <summary>
    ///     Restamping a scope that never wrote leaves the router empty.
    /// </summary>
    [Fact]
    public void Restamp_WithoutAWrite_RecordsNothing()
    {
        ManualTimeProvider clock = new();
        StorageReadRouter router = EligibleRouter(clock);
        StoragePrincipal principal = new(router);
        principal.Set("user:a");

        principal.Restamp();

        Assert.Equal(0, router.RememberedPrincipals);
    }

    /// <summary>
    ///     Routing keys derive from user IDs so requests for the same account share affinity and
    ///     different accounts do not.
    /// </summary>
    [Fact]
    public void KeyForUser_ForTheSameUser_IsTheSameWhateverTheCredential()
    {
        Guid id = Guid.NewGuid();

        Assert.Equal(StoragePrincipal.KeyForUser(id), StoragePrincipal.KeyForUser(id));
        Assert.NotEqual(
            StoragePrincipal.KeyForUser(id),
            StoragePrincipal.KeyForUser(Guid.NewGuid())
        );
    }

    /// <summary>
    ///     This router remembers the principals it was told about; everything else is the real
    ///     router.
    /// </summary>
    private sealed class RecordingRouter : IStorageReadRouter
    {
        private readonly StorageReadRouter inner = new(false);

        /// <summary>
        ///     Collects the principal keys that report writes during the test.
        /// </summary>
        public List<string> Writes { get; } = [];

        /// <summary>
        ///     Reports whether the wrapped router has a primary and replica split.
        /// </summary>
        public bool SplitConfigured => inner.SplitConfigured;

        /// <summary>
        ///     Reports whether the wrapped router is ready to route reads.
        /// </summary>
        public bool IsEnabled => inner.IsEnabled;

        /// <summary>
        ///     Reports replica read decisions made by the wrapped router.
        /// </summary>
        public long ReadsToReplica => inner.ReadsToReplica;

        /// <summary>
        ///     Reports primary read decisions made by the wrapped router.
        /// </summary>
        public long ReadsToPrimary => inner.ReadsToPrimary;

        /// <summary>
        ///     Exposes the wrapped router's replica eligibility and measured lag.
        /// </summary>
        public ReplicaHealthStatus ReplicaHealth => inner.ReplicaHealth;

        /// <summary>
        ///     Delivers a probe result to the router used for read decisions.
        /// </summary>
        public void ReportReplicaHealth(ReplicaHealthStatus status) =>
            inner.ReportReplicaHealth(status);

        /// <summary>
        ///     Enables split routing on the wrapped router.
        /// </summary>
        public void Enable() => inner.Enable();

        /// <summary>
        ///     Records the principal key for the assertion over writes from request scopes.
        /// </summary>
        public void RecordWrite(string principalKey) => Writes.Add(principalKey);

        /// <summary>
        ///     Leaves read-target decisions to the wrapped router.
        /// </summary>
        public bool UseReplica(StorageReadIntent intent, string principalKey) =>
            inner.UseReplica(intent, principalKey);
    }

    /// <summary>
    ///     A save through a context tells the principal of the scope that resolved the context,
    ///     and only that scope's principal; a scope that only reads tells nobody.
    /// </summary>
    [Fact]
    public async Task SaveChanges_InAScopeWithAPrincipal_RecordsTheWriteForThatPrincipalOnly()
    {
        string file = Path.Combine(Path.GetTempPath(), $"ninlil-ryow-{Guid.NewGuid():N}.sqlite3");
        try
        {
            RecordingRouter router = new();
            ServiceCollection services = new();
            services.AddLogging();
            services.AddSingleton<IStorageReadRouter>(router);
            services.AddNinlilDnsEntityFrameworkCore(
                new ConfigurationBuilder()
                    .AddInMemoryCollection(
                        new Dictionary<string, string>
                        {
                            ["Storage:Engine"] = "Sqlite",
                            ["Storage:ConnectionString"] = $"Data Source={file}",
                        }
                    )
                    .Build()
            );
            await using ServiceProvider provider = services.BuildServiceProvider(
                validateScopes: true
            );

            await using (AsyncServiceScope setup = provider.CreateAsyncScope())
                await setup
                    .ServiceProvider.GetRequiredService<NinlilDnsContext>()
                    .Database.EnsureCreatedAsync();

            await using (AsyncServiceScope writer = provider.CreateAsyncScope())
            {
                writer.ServiceProvider.GetRequiredService<StoragePrincipal>().Set("user:writer");
                await writer
                    .ServiceProvider.GetRequiredService<IZoneRepository>()
                    .AddAsync(new ZoneEntity { Id = Guid.NewGuid(), Name = "ryow.test." });
                await writer.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();

                Assert.True(
                    writer.ServiceProvider.GetRequiredService<StoragePrincipal>().HasWritten
                );
            }

            await using (AsyncServiceScope reader = provider.CreateAsyncScope())
            {
                reader.ServiceProvider.GetRequiredService<StoragePrincipal>().Set("user:reader");
                Assert.Equal(
                    1,
                    await reader.ServiceProvider.GetRequiredService<IZoneRepository>().CountAsync()
                );

                Assert.False(
                    reader.ServiceProvider.GetRequiredService<StoragePrincipal>().HasWritten
                );
            }

            Assert.Equal(["user:writer"], router.Writes);
        }
        finally
        {
            TemporaryFiles.DeleteSqliteDatabase(file);
        }
    }
}
