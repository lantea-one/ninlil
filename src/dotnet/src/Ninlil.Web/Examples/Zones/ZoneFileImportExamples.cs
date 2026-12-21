using Ninlil.Dns.Server.Authoritative.ZoneFiles;
using Ninlil.Web.Models;
using Swashbuckle.AspNetCore.Filters;

// Define our namespace.
namespace Ninlil.Web.Examples.Zones;

/// <summary>Shows how to preview an import before committing it.</summary>
public sealed class ZoneFileImportRequestExample : IExamplesProvider<ZoneFileImportRequest>
{
    /// <inheritdoc />
    public ZoneFileImportRequest GetExamples() =>
        new(
            """
            $ORIGIN example.test.
            $TTL 3600
            @ IN SOA ns hostmaster 1 3600 600 604800 300
            @ IN NS ns
            ns IN A 192.0.2.53
            """
        );
}

/// <summary>Shows the number of records that a preview would add, remove or retain.</summary>
public sealed class ZoneFileImportResultExample : IExamplesProvider<ZoneFileImportResult>
{
    /// <inheritdoc />
    public ZoneFileImportResult GetExamples() => new(null, "example.test.", 3, 0, 0, [], true);
}
