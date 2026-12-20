using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using Microsoft.Extensions.DependencyInjection;
using Ninlil.Benchmarks.Storage;
using Ninlil.Dhcp.Data.Abstractions.Repository;

// Define our namespace.
namespace Ninlil.Benchmarks.Dhcp;

/// <summary>Measures one database read of all active lease counts for dashboard statistics.</summary>
[Config(typeof(StorageConfig))]
public class DhcpLeaseStatisticsBenchmarks : StorageBenchmarkBase
{
    /// <summary>Fetches one count per scope and protocol with active leases.</summary>
    [Benchmark]
    public Task<IReadOnlyList<ActiveLeaseCount>> CountActiveByScope() =>
        InScopeAsync(provider =>
            provider
                .GetRequiredService<ILeaseRepository>()
                .CountActiveByScopeAsync(DateTimeOffset.UtcNow)
        );
}
