// Define our namespace.
namespace Ninlil.Web.Models;

/// <summary>Reports the distribution of DNS queries across dimensions.</summary>
/// <param name="QueryTypes">The counts by record type.</param>
/// <param name="ResponseCodes">The counts by response code.</param>
/// <param name="AnswerSources">The counts by answer source.</param>
public sealed record DnsStatisticsMix(
    IReadOnlyList<StatisticsCount> QueryTypes,
    IReadOnlyList<StatisticsCount> ResponseCodes,
    IReadOnlyList<StatisticsCount> AnswerSources
);
