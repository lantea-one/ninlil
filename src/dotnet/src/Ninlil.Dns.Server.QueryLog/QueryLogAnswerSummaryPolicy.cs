using Microsoft.Extensions.Options;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Server.Core.Events;

// Define our namespace.
namespace Ninlil.Dns.Server.QueryLog;

/// <summary>
///     Requests answer text only when the active query log can retain names. An answer can
///     repeat the queried name in its owner or record data, even after the question is redacted.
/// </summary>
internal sealed class QueryLogAnswerSummaryPolicy(IOptionsMonitor<QueryLoggingOptions> options)
    : IDnsAnswerSummaryPolicy
{
    /// <inheritdoc />
    public bool Enabled =>
        options.CurrentValue is { Enable: true, PrivacyLevel: QueryLogPrivacyLevelEnum.Full };
}
