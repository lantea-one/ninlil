using Ninlil.Web.Models;
using Swashbuckle.AspNetCore.Filters;

// Define our namespace.
namespace Ninlil.Web.Examples.IdentitySettings;

/// <summary>
///     This class supplies the Swagger example for <see cref="IdentitySettingsDetail" />, as
///     returned by <see cref="Controllers.IdentitySettingsController.Get" />.
/// </summary>
public class IdentitySettingsDetailExample : IExamplesProvider<IdentitySettingsDetail>
{
    /// <summary>
    ///     This method gives the default password rules and e-mail confirmation policy.
    /// </summary>
    public IdentitySettingsDetail GetExamples() => new(12, 1, true, true, true, true, true);
}
