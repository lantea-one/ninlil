using Ninlil.Dns.Common.Enum;

// Define our namespace.
namespace Ninlil.Web.Models;

/// <summary>
///     Selects a built-in list and a domain to add through the custom filter entry endpoint.
/// </summary>
/// <param name="Domain">The domain covered by the new rule.</param>
/// <param name="Action">The required list action, Allow or Block.</param>
public record CustomFilterEntryRequest(string Domain, DnsFilterListActionEnum? Action);

/// <summary>
///     Describes the stored entry and the state of its built-in list after a custom entry request.
/// </summary>
/// <param name="Entry">The added or existing entry.</param>
/// <param name="ListName">The display name of the list.</param>
/// <param name="IsDisabled">Whether the list is disabled and its entries are inactive.</param>
public record CustomFilterEntryResult(
    FilterListEntryDetail Entry,
    string ListName,
    bool IsDisabled
);
