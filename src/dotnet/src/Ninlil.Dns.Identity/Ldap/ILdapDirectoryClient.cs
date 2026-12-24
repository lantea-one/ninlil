using Ninlil.Dns.Identity.Options;

// Define our namespace.
namespace Ninlil.Dns.Identity.Ldap;

/// <summary>
///     The stable identifier and direct memberships read from the directory after a successful
///     bind. The sign-in service uses these to find an account and reconcile its mapped roles.
/// </summary>
public sealed record LdapDirectoryEntry(Guid ObjectId, IReadOnlyList<string> Groups);

/// <summary>Performs a user bind and reads the same entry over a verified TLS connection.</summary>
public interface ILdapDirectoryClient
{
    /// <summary>Returns the authenticated entry, or null if authentication or lookup fails.</summary>
    Task<LdapDirectoryEntry> BindAsync(
        LdapOptions options,
        string userName,
        string password,
        CancellationToken stoppingToken
    );
}
