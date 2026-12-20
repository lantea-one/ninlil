using System.Text.Json;
using Swashbuckle.AspNetCore.Filters;

// Define our namespace.
namespace Ninlil.Web.Examples.HygieneSettings;

/// <summary>Supplies the Swagger example for a DNS hygiene settings merge patch.</summary>
public class HygieneSettingsPatchRequestExample : IExamplesProvider<JsonElement>
{
    /// <summary>Enables rebind protection without changing other settings.</summary>
    public JsonElement GetExamples() =>
        JsonSerializer.SerializeToElement(new { rebindProtection = true });
}
