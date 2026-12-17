using Ninlil.Dns.Common.Enum;
using Ninlil.Web.Models;
using Swashbuckle.AspNetCore.Filters;

// Define our namespace.
namespace Ninlil.Web.Examples.QueryLog;

/// <summary>
///     This class supplies the Swagger example for a page of <see cref="DnsQueryLogEntryDetail" />,
///     as returned by <see cref="Controllers.QueryLogController.Search" />.
/// </summary>
public class DnsQueryLogEntryDetailPagedResultExample
    : IExamplesProvider<PagedResult<DnsQueryLogEntryDetail>>
{
    /// <summary>
    ///     Returns an A query answered by a block list and a successful dynamic update from
    ///     the same client.
    /// </summary>
    public PagedResult<DnsQueryLogEntryDetail> GetExamples() =>
        new(
            [
                new DnsQueryLogEntryDetail(
                    Guid.Parse("1a2b3c4d-5e6f-4708-9a0b-1c2d3e4f5061"),
                    DateTimeOffset.Parse("2026-08-31T14:03:12.481+00:00"),
                    "198.51.100.23",
                    DnsTransportProtocolEnum.Udp,
                    "ads.example.net",
                    DnsResourceRecordTypeEnum.A,
                    DnsResponseCodeEnum.NoError,
                    1,
                    "AA:BB:CC:DD:EE:FF",
                    InternetProtocolVersionEnum.IPv4,
                    Opcode: "Query",
                    AnswerSource: DnsAnswerSourceEnum.Blocked,
                    Upstream: null,
                    ElapsedMicroseconds: 420,
                    IsAuthenticData: false,
                    BlockKind: DnsBlockKindEnum.DomainList,
                    BlockListId: Guid.Parse("acdc0cae-86e3-498e-8bba-054804dca673"),
                    BlockListName: "Advertising",
                    BlockRule: "ads.example.net",
                    AnswerSummary: "ads.example.net. 60 IN A 0.0.0.0"
                ),
                new DnsQueryLogEntryDetail(
                    Guid.Parse("2b3c4d5e-6f70-4819-ab0c-2d3e4f506172"),
                    DateTimeOffset.Parse("2026-08-31T14:03:09.117+00:00"),
                    "198.51.100.23",
                    DnsTransportProtocolEnum.Udp,
                    "internal.example.com",
                    DnsResourceRecordTypeEnum.Soa,
                    DnsResponseCodeEnum.NoError,
                    0,
                    "AA:BB:CC:DD:EE:FF",
                    InternetProtocolVersionEnum.IPv4,
                    Opcode: "Update",
                    AnswerSource: DnsAnswerSourceEnum.Authoritative,
                    Upstream: null,
                    ElapsedMicroseconds: 1860,
                    IsAuthenticData: false,
                    BlockKind: null,
                    BlockListId: null,
                    BlockListName: null,
                    BlockRule: null,
                    AnswerSummary: null
                ),
            ],
            0,
            50,
            2
        );
}
