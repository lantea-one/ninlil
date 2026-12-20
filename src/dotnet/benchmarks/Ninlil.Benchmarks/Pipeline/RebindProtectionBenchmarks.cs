using BenchmarkDotNet.Attributes;
using Ninlil.Benchmarks.Storage;
using static Ninlil.Benchmarks.Pipeline.PipelineBenchmarkHost;

// Define our namespace.
namespace Ninlil.Benchmarks.Pipeline;

/// <summary>
///     Compares the same public A answer in the warm forwarder cache with and without
///     rebind protection. The full pipeline includes the response checks and event path.
/// </summary>
[Config(typeof(StorageConfig))]
public class RebindProtectionBenchmarks
{
    private PipelineBenchmarkHost _host;
    private byte[] _query;

    /// <summary>Whether the resolver checks the cached address before returning it.</summary>
    [Params(false, true)]
    public bool Enabled { get; set; }

    /// <summary>Warms the cache and checks that hits need no database or upstream traffic.</summary>
    [GlobalSetup]
    public async Task SetupAsync()
    {
        _host = await StartAsync(
            FeatureSetEnum.Full,
            BenchmarkEnvironment.Scale,
            rebindProtection: Enabled
        );
        await _host.WarmUpAndCheckAsync();
        await _host.ExpectNoDatabaseCommandsAsync();
        _query = BuildQuery(_host.NameFor(ScenarioEnum.ForwardedCacheHit));
    }

    /// <summary>Runs one query through the pipeline and waits for the encoded response.</summary>
    [Benchmark]
    public Task<int> PublicAddress() => _host.QueryAsync(_query);

    /// <summary>Stops the server and its loopback upstream.</summary>
    [GlobalCleanup]
    public async Task CleanupAsync() => await _host.DisposeAsync();
}
