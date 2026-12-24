using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Web.Models;

// Define our namespace.
namespace Ninlil.Web.Routing;

/// <summary>
///     Settings that can move a zone grant to another namespace or direct writes into another
///     authority. A scoped editor may change other settings while these stay fixed.
/// </summary>
internal readonly record struct ZoneAuthority(
    string Name,
    ZoneTypeEnum Type,
    Guid? CloudCredential,
    string CloudZone,
    bool? ManagePtr,
    int? Ipv4Prefix,
    int? Ipv6Prefix
)
{
    internal static ZoneAuthority From(ZoneEntity zone) =>
        new(
            zone.Name,
            zone.Type,
            zone.CloudProviderCredentialId,
            zone.CloudProviderZoneId,
            zone.AutoManagePtrRecords,
            zone.PtrIpv4PrefixLength,
            zone.PtrIpv6PrefixLength
        );

    internal static ZoneAuthority From(ZoneWriteRequest request) =>
        new(
            request.Name,
            request.Type,
            request.CloudProviderCredentialId,
            request.CloudProviderZoneId,
            request.AutoManagePtrRecords,
            request.PtrIpv4PrefixLength,
            request.PtrIpv6PrefixLength
        );
}
