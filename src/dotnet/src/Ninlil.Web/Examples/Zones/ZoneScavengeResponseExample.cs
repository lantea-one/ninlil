using Ninlil.Web.Models;
using Swashbuckle.AspNetCore.Filters;

// Define our namespace.
namespace Ninlil.Web.Examples.Zones;

/// <summary>
///     Supplies an example for the number of stale dynamic records removed by
///     <see cref="Controllers.ZonesController.Scavenge" />.
/// </summary>
public class ZoneScavengeResponseExample : IExamplesProvider<ZoneScavengeResponse>
{
    /// <inheritdoc />
    public ZoneScavengeResponse GetExamples() => new(2);
}
