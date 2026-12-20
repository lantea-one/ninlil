using System.Net;
using Docker.DotNet;
using Ninlil.Dns.Common.Enum;

// Define our namespace.
namespace Ninlil.Dns.Data.Integration.Tests.Fixtures;

/// <summary>Exercises fixture startup and cleanup with fake engine hosts.</summary>
public sealed class EngineFixtureBaseTests
{
    /// <summary>Each retry starts a fresh host after cleaning up the failed attempt.</summary>
    [Fact]
    public async Task InitializeAsync_AfterDockerPortCollision_ReplacesFailedHost()
    {
        FakeEngineHost first = new(PortCollision());
        FakeEngineHost second = new(requiredDisposedHost: first);
        FakeEngineFixture fixture = CreateFixture(first, second);

        Exception error = await Record.ExceptionAsync(fixture.InitializeAsync);
        EngineHost active = fixture.CurrentHost;
        await fixture.DisposeAsync();

        Assert.Null(error);
        Assert.Same(second, active);
        Assert.Equal(1, first.Starts);
        Assert.Equal(1, first.Disposals);
        Assert.Equal(1, second.Starts);
        Assert.Equal(1, second.Disposals);
    }

    /// <summary>Three failed attempts are cleaned up and the last failure reaches xUnit.</summary>
    [Fact]
    public async Task InitializeAsync_AfterThreePortCollisions_SurfacesLastFailure()
    {
        DockerApiException finalError = PortCollision();
        FakeEngineHost first = new(PortCollision());
        FakeEngineHost second = new(PortCollision(), first);
        FakeEngineHost third = new(finalError, second);
        FakeEngineHost extra = new();
        FakeEngineFixture fixture = CreateFixture(first, second, third, extra);

        Exception error = await Record.ExceptionAsync(fixture.InitializeAsync);
        int finalDisposals = third.Disposals;
        await fixture.DisposeAsync();

        Assert.Same(finalError, error);
        Assert.Equal(1, finalDisposals);
        Assert.Equal(0, extra.Starts);
        Assert.All(
            new[] { first, second, third },
            host =>
            {
                Assert.Equal(1, host.Starts);
                Assert.Equal(1, host.Disposals);
            }
        );
    }

    /// <summary>A failure outside Docker port publication ends startup immediately.</summary>
    [Fact]
    public async Task InitializeAsync_OnUnrelatedStartupFailure_CleansUpWithoutRetry()
    {
        DockerApiException failure = new(
            HttpStatusCode.InternalServerError,
            """{"message":"container startup failed: address already in use"}"""
        );
        FakeEngineHost first = new(failure);
        FakeEngineHost extra = new();
        FakeEngineFixture fixture = CreateFixture(first, extra);

        Exception error = await Record.ExceptionAsync(fixture.InitializeAsync);
        int disposals = first.Disposals;
        await fixture.DisposeAsync();

        Assert.Same(failure, error);
        Assert.Equal(1, disposals);
        Assert.Equal(1, first.Disposals);
        Assert.Equal(0, extra.Starts);
        Assert.Equal(0, extra.Disposals);
    }

    private static FakeEngineFixture CreateFixture(params FakeEngineHost[] hosts)
    {
        Queue<FakeEngineHost> remaining = new(hosts);
        return new FakeEngineFixture(remaining.Dequeue);
    }

    private static DockerApiException PortCollision() =>
        new(
            HttpStatusCode.InternalServerError,
            """
            {"message":"failed to set up container networking: driver failed programming external connectivity on endpoint fixture (id): error while calling RootlessKit PortManager.AddPort(): listen tcp4 0.0.0.0:33510: bind: address already in use"}
            """
        );

    /// <summary>Exposes the active host so tests can verify replacement.</summary>
    private sealed class FakeEngineFixture(Func<EngineHost> createHost)
        : EngineFixtureBase(createHost)
    {
        /// <summary>The host the fixture uses to create databases.</summary>
        public EngineHost CurrentHost => Host;
    }

    /// <summary>Simulates startup errors and tracks calls without connecting to Docker.</summary>
    private sealed class FakeEngineHost(
        Exception startupFailure = null,
        FakeEngineHost requiredDisposedHost = null
    ) : EngineHost
    {
        /// <summary>Number of times the fixture asks the host to start.</summary>
        public int Starts { get; private set; }

        /// <summary>Number of times the fixture releases the host.</summary>
        public int Disposals { get; private set; }

        /// <inheritdoc />
        public override StorageEngineEnum Engine => StorageEngineEnum.PostgreSql;

        /// <inheritdoc />
        public override Task StartAsync()
        {
            Starts++;
            if (requiredDisposedHost is not null)
                Assert.Equal(1, requiredDisposedHost.Disposals);
            return startupFailure is null ? Task.CompletedTask : Task.FromException(startupFailure);
        }

        /// <inheritdoc />
        public override ValueTask DisposeAsync()
        {
            Disposals++;
            return ValueTask.CompletedTask;
        }

        /// <inheritdoc />
        public override string BuildConnectionString(string databaseName) =>
            throw new NotSupportedException();
    }
}
