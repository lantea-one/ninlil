using Ninlil.Dns.Common.Enum;
using Ninlil.Web.Controllers;
using Ninlil.Web.Models;
using Swashbuckle.AspNetCore.Filters;

// Define our namespace.
namespace Ninlil.Web.Examples.FilterListEntries;

/// <summary>Shows the saved domain entry and whether the built-in list is active.</summary>
public sealed class CustomFilterEntryResultExample : IExamplesProvider<CustomFilterEntryResult>
{
    /// <inheritdoc />
    public CustomFilterEntryResult GetExamples() =>
        new(
            new FilterListEntryDetail(
                Guid.Parse("57cc8af0-c9ef-4e94-ab67-c29ed4628f00"),
                FilterListEntriesController.CustomBlockListId,
                "ads.example.net",
                null,
                DnsFilterEntryKindEnum.Domain,
                DateTimeOffset.Parse("2026-07-01T08:10:00+00:00")
            ),
            "Custom block",
            false
        );
}
