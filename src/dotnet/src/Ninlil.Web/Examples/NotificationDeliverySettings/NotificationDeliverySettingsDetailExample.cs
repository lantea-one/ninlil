using Ninlil.Web.Models;
using Swashbuckle.AspNetCore.Filters;

// Define our namespace.
namespace Ninlil.Web.Examples.NotificationDeliverySettings;

/// <summary>
///     This class supplies the Swagger example for <see cref="NotificationDeliverySettingsDetail" />, as
///     returned by <see cref="Controllers.NotificationDeliverySettingsController.Get" />.
/// </summary>
public class NotificationDeliverySettingsDetailExample
    : IExamplesProvider<NotificationDeliverySettingsDetail>
{
    /// <summary>
    ///     This method returns the defaults of
    ///     <see cref="Ninlil.Dns.Server.Notifications.NotificationDeliveryOptions" />.
    /// </summary>
    public NotificationDeliverySettingsDetail GetExamples() =>
        new(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(10));
}
