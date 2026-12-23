using Ninlil.Dns.Common.Wire;

// Define our namespace.
namespace Ninlil.Dns.Server.Core.Events;

/// <summary>
///     Lets an in-process subscriber request address data for selected DNS answers without
///     enabling query log summaries or sending addresses to a message broker.
/// </summary>
public interface IDnsAnswerAddressPolicy
{
    /// <summary>Whether a successful answer for this question name needs an address snapshot.</summary>
    bool ShouldCapture(DnsName name);
}
