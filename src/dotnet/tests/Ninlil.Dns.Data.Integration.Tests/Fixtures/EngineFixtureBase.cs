using System.Net;
using Docker.DotNet;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Ninlil.Dns.Common.Enum;

// Define our namespace.
namespace Ninlil.Dns.Data.Integration.Tests.Fixtures;

/// <summary>
///     This class is the base of the per-engine xUnit collection fixtures of this project. A
///     fixture wraps one <see cref="EngineHost" /> (the host starts the Docker container for its
///     engine once per test run, shared by every test class in its collection) and hands each
///     test its own empty database through <see cref="CreateDatabaseAsync" />, so tests never
///     see each other's rows. The hosts live in <c>Ninlil.Dns.Data.EngineHosts</c>, shared with
///     the benchmarks. All tests that use a container fixture need a working Docker daemon and
///     carry <c>[Trait("Category", "RequiresDocker")]</c> (the pull-request pipeline skips that
///     category).
/// </summary>
/// <param name="createHost">Creates a fresh host for a container start attempt.</param>
public abstract class EngineFixtureBase(Func<EngineHost> createHost) : IAsyncLifetime
{
    private const int MaxStartAttempts = 3;
    private EngineHost host = createHost();

    /// <summary>
    ///     This property contains the host this fixture wraps.
    /// </summary>
    protected EngineHost Host => host;

    /// <summary>
    ///     This property contains the storage engine this fixture provides.
    /// </summary>
    public StorageEngineEnum Engine => host.Engine;

    /// <summary>
    ///     Starts the engine and replaces the host if Docker cannot publish its assigned port.
    /// </summary>
    public async Task InitializeAsync()
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                await host.StartAsync();
                return;
            }
            catch (Exception startFailure)
            {
                try
                {
                    await DisposeAsync();
                }
                catch (Exception cleanupFailure)
                {
                    throw new AggregateException(startFailure, cleanupFailure);
                }

                // RootlessKit can lose a race for Docker's assigned port. A new host lets
                // Docker allocate another port without leaving part of the fixture running.
                if (attempt == MaxStartAttempts || !IsPublishedPortCollision(startFailure))
                    throw;

                host = createHost();
            }
        }
    }

    private static bool IsPublishedPortCollision(Exception failure) =>
        failure is DockerApiException { StatusCode: HttpStatusCode.InternalServerError } docker
        && docker.ResponseBody?.Contains(
            "RootlessKit PortManager.AddPort()",
            StringComparison.Ordinal
        ) == true
        && docker.ResponseBody.Contains("bind: address already in use", StringComparison.Ordinal);

    /// <summary>
    ///     This method stops and removes the engine's container.
    /// </summary>
    public Task DisposeAsync() =>
        Interlocked.Exchange(ref host, null)?.DisposeAsync().AsTask() ?? Task.CompletedTask;

    /// <summary>
    ///     This method creates a new, empty database with a unique name and a service provider
    ///     that uses it: the DNS and DHCP repositories of the engine, a unit of work and logging.
    ///     On a relational engine the schema is created from the entity model with
    ///     <c>EnsureCreatedAsync</c> (not the migrations), unless <paramref name="createSchema" />
    ///     is false: a migration test passes false and applies the migrations itself.
    /// </summary>
    /// <param name="createSchema">
    ///     Whether to create the schema from the entity model. Ignored on MongoDB.
    /// </param>
    /// <param name="configureServices">
    ///     An optional callback that adds services after the storage wiring, for example a
    ///     logger provider that records what the context logs.
    /// </param>
    public Task<EngineDatabase> CreateDatabaseAsync(
        bool createSchema = true,
        Action<IServiceCollection, IConfiguration> configureServices = null
    ) => host.CreateDatabaseAsync(createSchema: createSchema, configureServices: configureServices);

    /// <summary>
    ///     This method creates a new database with the least-privilege login of the engine; see
    ///     <see cref="EngineHost.CreateLeastPrivilegeDatabaseAsync" />.
    /// </summary>
    /// <param name="createSchema">Whether to create the schema from the entity model.</param>
    public Task<EngineDatabase> CreateLeastPrivilegeDatabaseAsync(bool createSchema = false) =>
        host.CreateLeastPrivilegeDatabaseAsync(createSchema);
}
