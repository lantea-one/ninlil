// Define our namespace.
namespace Ninlil.Dns.Server.Notifications;

/// <summary>
///     Selects how the renderer escapes substituted values for a notification's destination.
/// </summary>
public enum NotificationTemplateEscapeMode
{
    /// <summary>Escape values for use inside JSON string literals.</summary>
    Json,

    /// <summary>Escape values as text in an HTML message.</summary>
    Html,

    /// <summary>Insert values as plain text.</summary>
    None,
}
