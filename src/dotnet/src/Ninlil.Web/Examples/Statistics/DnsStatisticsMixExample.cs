using Ninlil.Web.Models;
using Swashbuckle.AspNetCore.Filters;

// Define our namespace.
namespace Ninlil.Web.Examples.Statistics;

/// <summary>Illustrates the statistics response returned to dashboard callers.</summary>
public sealed class DnsStatisticsMixExample : IExamplesProvider<DnsStatisticsMix>
{
    /// <inheritdoc />
    public DnsStatisticsMix GetExamples() =>
        new(
            [new("A", 170), new("AAAA", 80)],
            [new("NOERROR", 242), new("NXDOMAIN", 7), new("SERVFAIL", 1)],
            [new("Cache", 110), new("Forwarder", 115), new("Blocked", 25)]
        );
}
