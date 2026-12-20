using Ninlil.Dns.Common.Enum;
using Ninlil.Web.Models;
using Swashbuckle.AspNetCore.Filters;

// Define our namespace.
namespace Ninlil.Web.Examples.FilterListEntries;

/// <summary>Shows how to add a domain to the built-in block list.</summary>
public sealed class CustomFilterEntryRequestExample : IExamplesProvider<CustomFilterEntryRequest>
{
    /// <inheritdoc />
    public CustomFilterEntryRequest GetExamples() =>
        new("ads.example.net", DnsFilterListActionEnum.Block);
}
