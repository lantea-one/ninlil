using Ninlil.Dns.Server.Presets;
using Ninlil.Web.Models;
using Swashbuckle.AspNetCore.Filters;

// Define our namespace.
namespace Ninlil.Web.Examples.Presets;

/// <summary>
///     This class supplies the Swagger example for the <see cref="PresetSummary" /> list returned
///     by <see cref="Controllers.PresetsController.List" />.
/// </summary>
public class PresetSummaryListExample : IExamplesProvider<IReadOnlyList<PresetSummary>>
{
    /// <summary>
    ///     This method returns all presets of <see cref="DnsServerPresetCatalog" /> in catalog
    ///     order, with their names, descriptions and setting and subscription counts as the catalog
    ///     has them.
    /// </summary>
    public IReadOnlyList<PresetSummary> GetExamples() =>
        DnsServerPresetCatalog
            .All.Select(preset => new PresetSummary(
                preset.Name,
                preset.Description,
                preset.ConfigurationSettings.Count,
                preset.FilterListSubscriptions.Count
            ))
            .ToList();
}
