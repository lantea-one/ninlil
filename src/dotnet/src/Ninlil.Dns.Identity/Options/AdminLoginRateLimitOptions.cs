// Define our namespace.
namespace Ninlil.Dns.Identity.Options;

/// <summary>
///     Configures the admin sign-in and account recovery middleware at startup from
///     <c>DnsServer:AdminLoginRateLimit</c>. Password sign-in, second-factor sign-in and
///     e-mail sign-in codes share one budget. Password reset requests, token submissions
///     and e-mail change confirmations use a separate budget. Changes require a restart.
///     <para>
///         Each node enforces its local budget with a 429 response once the permits run out.
///         When the Valkey shared rate limit is enabled, locally admitted attempts must also
///         fit within the cluster budget. A Valkey outage leaves the local limit in force.
///     </para>
///     <para>
///         Each IPv4 address or IPv6 /64 has its own partition. Counting by source network
///         prevents a caller who knows an administrator's username from exhausting that
///         administrator's budget at another address. Wrong passwords do not cause Identity
///         account lockout, so these limits bound password guessing.
///     </para>
/// </summary>
public sealed class AdminLoginRateLimitOptions
{
    /// <summary>
    ///     This constant contains the configuration section name this class binds to.
    /// </summary>
    public const string SectionName = "DnsServer:AdminLoginRateLimit";

    /// <summary>
    ///     This property controls whether the limiter rejects anything. When
    ///     <see langword="false" />, <c>ServiceCollectionAdminLoginRateLimitingExtension</c> still
    ///     registers the named policy (so the sign-in endpoints do not fail for referencing a missing
    ///     policy), backed by a partition that never limits. It defaults to <see langword="true" />:
    ///     capability-expanding settings default to off, but this one only hardens an endpoint that
    ///     is already exposed, like DNSSEC validation and the query log, which also default on.
    /// </summary>
    public bool Enable { get; set; } = true;

    /// <summary>
    ///     How many requests each client network can make per policy in one <see cref="Window" />.
    ///     Further requests receive <c>429 Too Many Requests</c>. Defaults to 5.
    /// </summary>
    public int PermitLimit { get; set; } = 5;

    /// <summary>
    ///     This property contains the fixed window <see cref="PermitLimit" /> is counted over. Once a
    ///     client reaches the limit, further attempts are rejected until the window ends, so it is
    ///     also how long that client is blocked. Defaults to five minutes.
    /// </summary>
    public TimeSpan Window { get; set; } = TimeSpan.FromMinutes(5);
}
