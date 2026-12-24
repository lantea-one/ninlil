using Ninlil.Dns.Identity.Ldap;
using Ninlil.Dns.Server.Core.Events;

// Define our namespace.
namespace Ninlil.Web.Services;

/// <summary>Publishes directory account changes through the same cluster sync path as local edits.</summary>
internal sealed class LdapAccountChangeNotifier(IDnsServerEventPublisher publisher)
    : ILdapAccountChangeNotifier
{
    /// <inheritdoc />
    public void Changed(Guid userId) =>
        publisher.Publish(new UserAccountChangedEvent(DateTimeOffset.UtcNow, userId));
}
