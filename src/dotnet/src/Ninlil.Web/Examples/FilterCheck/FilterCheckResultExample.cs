using Ninlil.Dns.Common.Enum;
using Ninlil.Web.Models;
using Swashbuckle.AspNetCore.Filters;

// Define our namespace.
namespace Ninlil.Web.Examples.FilterCheck;

/// <summary>Shows the list and rule behind a domain denial in Swagger UI.</summary>
public sealed class FilterCheckResultExample : IExamplesProvider<FilterCheckResult>
{
    /// <inheritdoc />
    public FilterCheckResult GetExamples() =>
        new(
            "Blocked",
            true,
            [
                new(
                    new Guid("d9b5ba9d-d5dd-403b-b4ce-b640f72f13e5"),
                    "Ads",
                    DnsFilterListActionEnum.Block,
                    "ads.example.test",
                    false
                ),
            ],
            null
        );
}
