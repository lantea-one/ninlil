using Ninlil.Dns.Common.Enum;

// Define our namespace.
namespace Ninlil.Web.Models;

/// <summary>
///     This record is the REST shape of the forwarding engine settings (configuration section
///     <c>DnsServer:Forwarding</c>) that <c>GET /api/forwarding-settings</c> returns. Nothing in it
///     is secret, so a <c>PATCH</c> to the same endpoint accepts the same fields. The forwarders
///     themselves are a separate resource (<c>/api/forwarders</c>); this record holds the on/off
///     switch, failover and health-check tuning, and the forwarded-answer cache settings that apply
///     to all of them.
/// </summary>
/// <param name="Enable">Whether the configured forwarders are used at all. Defaults to <see langword="false" />. Forwarding also needs the client to set the recursion-desired bit and to be allowed recursion: either the recursive setting EnableRecursion is on, or an access rule grants the client recursion access.</param>
/// <param name="FailoverStrategy">How one forwarder is picked among several. Defaults to health-checked round robin.</param>
/// <param name="HealthCheckInterval">How often each forwarder's health is probed under health-checked round robin and fastest response. Defaults to 30 seconds.</param>
/// <param name="PerForwarderTimeout">How long one forwarder may take to answer before the attempt counts as failed. Defaults to 3 seconds.</param>
/// <param name="EnableCache">Whether forwarded answers are cached. Defaults to <see langword="true" />.</param>
/// <param name="MaxCacheEntries">How many forwarded answers may be cached before the soonest to expire are evicted. Defaults to 10000.</param>
/// <param name="MinimumCacheTimeToLive">Optional TTL floor for new cache entries, subject to protocol and signature limits. Zero disables it.</param>
/// <param name="MaximumCacheTimeToLive">Optional TTL ceiling for new cache entries. Zero disables it. Both bounds accept whole seconds from zero to seven days.</param>
/// <param name="PersistCache">Save fresh forwarded answers in a protected local snapshot on orderly shutdown and restore them at startup. Defaults to false.</param>
public record ForwardingSettingsDetail(
    bool Enable,
    ForwarderFailoverStrategyEnum FailoverStrategy,
    TimeSpan HealthCheckInterval,
    TimeSpan PerForwarderTimeout,
    bool EnableCache,
    int MaxCacheEntries,
    TimeSpan MinimumCacheTimeToLive,
    TimeSpan MaximumCacheTimeToLive,
    bool PersistCache
);
