// Define our namespace.
namespace Ninlil.Dns.Server.Notifications;

/// <summary>
///     Carries a sender's result to the delivery service for scheduling or to a test caller
///     that needs a result without recording a delivery.
/// </summary>
/// <param name="Success">Whether every destination accepted the notification.</param>
/// <param name="StatusCode">The HTTP response code, when available.</param>
/// <param name="ErrorMessage">A failure description safe to show in history, or null on success.</param>
/// <param name="IsPermanent">Whether to stop retrying even when attempts remain.</param>
public sealed record DeliveryAttemptOutcome(
    bool Success,
    int? StatusCode,
    string ErrorMessage,
    bool IsPermanent = false
);
