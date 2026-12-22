using System.Net;
using Microsoft.Extensions.Options;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Server.Core.AccessControl;
using Ninlil.Dns.Server.Core.RateLimiting;
using Ninlil.Dns.Server.RateLimiting.Tests.Fakes;

// Define our namespace.
namespace Ninlil.Dns.Server.RateLimiting.Tests;

/// <summary>
///     This class tests the per-IP token bucket in <see cref="TokenBucketDnsRateLimiter" />
///     (<see cref="TokenBucketDnsRateLimiter.TryAcquireAsync" />): burst, refill, per-client
///     independence, failing open when the table is full, cleanup of idle buckets and the
///     access-control bypass. It constructs the limiter directly, with a fake access-control
///     engine where needed.
/// </summary>
public class TokenBucketDnsRateLimiterTests
{
    private static readonly IPAddress ClientA = IPAddress.Parse("203.0.113.10");
    private static readonly IPAddress ClientB = IPAddress.Parse("203.0.113.20");

    private static TokenBucketDnsRateLimiter CreateLimiter(
        DnsRateLimitOptions options,
        IDnsAccessControlEngine accessControlEngine = null,
        Func<double> randomSource = null
    ) => new(Options.Create(options), accessControlEngine, randomSource);

    /// <summary>Checks that disabling the per-client limiter admits all requests.</summary>
    [Fact]
    public async Task DisabledLimiterAlwaysAllows()
    {
        TokenBucketDnsRateLimiter limiter = CreateLimiter(
            new DnsRateLimitOptions
            {
                Enable = false,
                BurstSize = 1,
                QueriesPerSecond = 0,
            }
        );

        for (int i = 0; i < 10; i++)
            Assert.True(await limiter.TryAcquireAsync(ClientA));
    }

    /// <summary>
    ///     Checks that an address can spend its burst allowance before the next request is denied.
    /// </summary>
    [Fact]
    public async Task AllowsUpToBurstSizeThenDeniesTheNextQuery()
    {
        TokenBucketDnsRateLimiter limiter = CreateLimiter(
            new DnsRateLimitOptions
            {
                Enable = true,
                BurstSize = 3,
                QueriesPerSecond = 0,
            }
        );

        Assert.True(await limiter.TryAcquireAsync(ClientA));
        Assert.True(await limiter.TryAcquireAsync(ClientA));
        Assert.True(await limiter.TryAcquireAsync(ClientA));
        Assert.False(await limiter.TryAcquireAsync(ClientA));
    }

    /// <summary>Checks that the elapsed time replenishes a client's spent tokens.</summary>
    [Fact]
    public async Task RefillsTokensOverTime()
    {
        // The limiter reads the system clock, so the rate is slow enough (one token per two
        // seconds) that a stalled thread on a loaded machine cannot refill the bucket between the
        // two acquisitions below, and the refill is awaited by polling instead of a fixed delay.
        TokenBucketDnsRateLimiter limiter = CreateLimiter(
            new DnsRateLimitOptions
            {
                Enable = true,
                BurstSize = 1,
                QueriesPerSecond = 0.5,
            }
        );

        Assert.True(await limiter.TryAcquireAsync(ClientA));
        Assert.False(await limiter.TryAcquireAsync(ClientA));

        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(30));
        bool refilled = false;

        while (!refilled && !deadline.IsCancellationRequested)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(50));
            refilled = await limiter.TryAcquireAsync(ClientA);
        }

        Assert.True(refilled);
    }

    /// <summary>
    ///     Checks that one client exhausting its budget does not exhaust another client's.
    /// </summary>
    [Fact]
    public async Task TracksEachClientAddressIndependently()
    {
        TokenBucketDnsRateLimiter limiter = CreateLimiter(
            new DnsRateLimitOptions
            {
                Enable = true,
                BurstSize = 1,
                QueriesPerSecond = 0,
            }
        );

        Assert.True(await limiter.TryAcquireAsync(ClientA));
        Assert.False(await limiter.TryAcquireAsync(ClientA));

        // ClientB has not queried before, so its bucket starts full whatever ClientA has spent.
        Assert.True(await limiter.TryAcquireAsync(ClientB));
    }

    /// <summary>Checks that a full tracking table allows requests from new addresses.</summary>
    [Fact]
    public async Task FailsOpenOnceTheTrackingTableIsFull()
    {
        TokenBucketDnsRateLimiter limiter = CreateLimiter(
            new DnsRateLimitOptions
            {
                Enable = true,
                BurstSize = 1,
                QueriesPerSecond = 0,
                MaxTrackedClients = 1,
            }
        );

        // ClientA takes the one tracking slot, then exhausts its budget.
        Assert.True(await limiter.TryAcquireAsync(ClientA));
        Assert.False(await limiter.TryAcquireAsync(ClientA));

        // ClientB would need a second slot, so it is let through (see
        // DnsRateLimitOptions.MaxTrackedClients).
        Assert.True(await limiter.TryAcquireAsync(ClientB));
    }

    /// <summary>Checks that cleanup removes stale client buckets and keeps active ones.</summary>
    [Fact]
    public void CleanupServiceSweepsStaleBucketsOnly()
    {
        TokenBucketDnsRateLimiter limiter = CreateLimiter(
            new DnsRateLimitOptions { Enable = true }
        );

        limiter.Buckets[ClientA] = new TokenBucketDnsRateLimiter.Bucket(1)
        {
            LastTouchedUtc = DateTimeOffset.UtcNow - TimeSpan.FromHours(1),
        };
        limiter.Buckets[ClientB] = new TokenBucketDnsRateLimiter.Bucket(1)
        {
            LastTouchedUtc = DateTimeOffset.UtcNow,
        };

        DnsRateLimitCleanupService cleanup = new(
            limiter,
            Options.Create(
                new DnsRateLimitOptions
                {
                    Enable = true,
                    TrackedClientExpiry = TimeSpan.FromMinutes(5),
                }
            )
        );

        cleanup.Sweep();

        Assert.False(limiter.Buckets.ContainsKey(ClientA));
        Assert.True(limiter.Buckets.ContainsKey(ClientB));
    }

    /// <summary>
    ///     Checks that a granted bypass capability allows traffic beyond the usual client budget.
    /// </summary>
    [Fact]
    public async Task ClientMatchingAnEnabledBypassRuleIsNeverLimitedEvenAfterExhaustingWhatWouldOtherwiseBeItsBudget()
    {
        FakeDnsAccessControlEngine accessControlEngine = new(
            DnsAccessControlCapabilityEnum.RateLimitBypass
        );
        accessControlEngine.Grant(ClientA);

        TokenBucketDnsRateLimiter limiter = CreateLimiter(
            new DnsRateLimitOptions
            {
                Enable = true,
                BurstSize = 1,
                QueriesPerSecond = 0,
            },
            accessControlEngine
        );

        // With these options a client without the bypass is denied after one query (see
        // AllowsUpToBurstSizeThenDeniesTheNextQuery). This client holds RateLimitBypass, so all
        // twenty succeed.
        for (int i = 0; i < 20; i++)
            Assert.True(await limiter.TryAcquireAsync(ClientA));

        // The bypass check runs before the bucket lookup, so no bucket is created.
        Assert.False(limiter.Buckets.ContainsKey(ClientA));
    }

    /// <summary>
    ///     Checks that clients outside the bypass grants remain subject to their per-client budget.
    /// </summary>
    [Fact]
    public async Task ClientNotMatchingAnyBypassRuleIsStillLimitedNormally()
    {
        FakeDnsAccessControlEngine accessControlEngine = new(
            DnsAccessControlCapabilityEnum.RateLimitBypass
        );
        accessControlEngine.Grant(ClientA);

        TokenBucketDnsRateLimiter limiter = CreateLimiter(
            new DnsRateLimitOptions
            {
                Enable = true,
                BurstSize = 1,
                QueriesPerSecond = 0,
            },
            accessControlEngine
        );

        // ClientB has no bypass, so it is limited normally although ClientA is exempt.
        Assert.True(await limiter.TryAcquireAsync(ClientB));
        Assert.False(await limiter.TryAcquireAsync(ClientB));
    }

    /// <summary>
    ///     Checks that the regular per-client budget still applies when no access-control engine is
    ///     available.
    /// </summary>
    [Fact]
    public async Task ANullAccessControlEngineLimitsEveryClientExactlyAsBeforeThisCapabilityExisted()
    {
        // No access-control engine (the default): no client is exempt.
        TokenBucketDnsRateLimiter limiter = CreateLimiter(
            new DnsRateLimitOptions
            {
                Enable = true,
                BurstSize = 1,
                QueriesPerSecond = 0,
            }
        );

        Assert.True(await limiter.TryAcquireAsync(ClientA));
        Assert.False(await limiter.TryAcquireAsync(ClientA));
    }
}

/// <summary>
///     This class tests the per-subnet layer of <see cref="TokenBucketDnsRateLimiter" />
///     (<see cref="TokenBucketDnsRateLimiter.CheckSubnetLimitAsync" />): IPv4 /24 and IPv6 /56
///     grouping, the truncate-or-drop split for UDP (with a fixed random source), dropping for
///     TCP, bypass CIDRs, failing open, cleanup, and independence from the per-IP layer. It
///     constructs the limiter directly.
/// </summary>
public class TokenBucketDnsRateLimiterSubnetTests
{
    // Two addresses in one IPv4 /24 (203.0.113.0/24): different IPs, same subnet.
    private static readonly IPAddress ClientA = IPAddress.Parse("203.0.113.10");
    private static readonly IPAddress ClientB = IPAddress.Parse("203.0.113.20");

    // A different IPv4 /24 (RFC 5737 TEST-NET-2), to show subnets are independent.
    private static readonly IPAddress ClientOtherSubnet = IPAddress.Parse("198.51.100.5");

    // Two addresses sharing one IPv6 /56 (RFC 3849 documentation prefix), and one outside it.
    private static readonly IPAddress Ipv6ClientA = IPAddress.Parse("2001:db8:0:0::1");
    private static readonly IPAddress Ipv6ClientB = IPAddress.Parse("2001:db8:0:ff::2");
    private static readonly IPAddress Ipv6ClientOtherSubnet = IPAddress.Parse("2001:db8:1::1");

    private static TokenBucketDnsRateLimiter CreateLimiter(
        DnsRateLimitOptions options,
        Func<double> randomSource = null
    ) => new(Options.Create(options), randomSource: randomSource);

    /// <summary>
    ///     Checks that disabling subnet limits admits every query regardless of volume.
    /// </summary>
    [Fact]
    public async Task DisabledLimiterAlwaysAllowsRegardlessOfVolume()
    {
        TokenBucketDnsRateLimiter limiter = CreateLimiter(
            new DnsRateLimitOptions { Enable = false, SubnetUdpQueryLimit = 1 }
        );

        for (int i = 0; i < 10; i++)
            Assert.Equal(
                DnsSubnetRateLimitDecisionEnum.Allow,
                await limiter.CheckSubnetLimitAsync(ClientA, isUdp: true)
            );
    }

    /// <summary>Checks that requests below a subnet's UDP cap are admitted.</summary>
    [Fact]
    public async Task AllowsUdpQueriesWithinTheSubnetsOwnLimit()
    {
        TokenBucketDnsRateLimiter limiter = CreateLimiter(
            new DnsRateLimitOptions
            {
                Enable = true,
                SubnetUdpQueryLimit = 3,
                SubnetSampleWindow = TimeSpan.FromHours(1),
            }
        );

        Assert.Equal(
            DnsSubnetRateLimitDecisionEnum.Allow,
            await limiter.CheckSubnetLimitAsync(ClientA, isUdp: true)
        );
        Assert.Equal(
            DnsSubnetRateLimitDecisionEnum.Allow,
            await limiter.CheckSubnetLimitAsync(ClientA, isUdp: true)
        );
        Assert.Equal(
            DnsSubnetRateLimitDecisionEnum.Allow,
            await limiter.CheckSubnetLimitAsync(ClientA, isUdp: true)
        );
    }

    /// <summary>
    ///     Checks that different source addresses within one IPv4 /24 spend the same subnet allowance.
    /// </summary>
    [Fact]
    public async Task TwoDifferentIPsInTheSameIPv4Slash24ShareOneSubnetBudget()
    {
        TokenBucketDnsRateLimiter limiter = CreateLimiter(
            new DnsRateLimitOptions
            {
                Enable = true,
                SubnetUdpQueryLimit = 2,
                SubnetSampleWindow = TimeSpan.FromHours(1),
                SubnetTruncatePercentage = 0,
            }
        );

        Assert.Equal(
            DnsSubnetRateLimitDecisionEnum.Allow,
            await limiter.CheckSubnetLimitAsync(ClientA, isUdp: true)
        );
        Assert.Equal(
            DnsSubnetRateLimitDecisionEnum.Allow,
            await limiter.CheckSubnetLimitAsync(ClientB, isUdp: true)
        );

        // ClientA and ClientB are different exact addresses but share one /24 -- the shared
        // budget is now exhausted regardless of which of the two queries next.
        Assert.Equal(
            DnsSubnetRateLimitDecisionEnum.Drop,
            await limiter.CheckSubnetLimitAsync(ClientA, isUdp: true)
        );
    }

    /// <summary>Checks that traffic from another IPv4 /24 has its own allowance.</summary>
    [Fact]
    public async Task ADifferentIPv4Slash24IsBucketedEntirelyIndependently()
    {
        TokenBucketDnsRateLimiter limiter = CreateLimiter(
            new DnsRateLimitOptions
            {
                Enable = true,
                SubnetUdpQueryLimit = 1,
                SubnetSampleWindow = TimeSpan.FromHours(1),
                SubnetTruncatePercentage = 0,
            }
        );

        Assert.Equal(
            DnsSubnetRateLimitDecisionEnum.Allow,
            await limiter.CheckSubnetLimitAsync(ClientA, isUdp: true)
        );
        Assert.Equal(
            DnsSubnetRateLimitDecisionEnum.Drop,
            await limiter.CheckSubnetLimitAsync(ClientA, isUdp: true)
        );

        // A genuinely different /24 has never been queried before, so its own budget is untouched
        // by ClientA's subnet already being exhausted.
        Assert.Equal(
            DnsSubnetRateLimitDecisionEnum.Allow,
            await limiter.CheckSubnetLimitAsync(ClientOtherSubnet, isUdp: true)
        );
    }

    /// <summary>
    ///     Checks that IPv6 sources in one /56 share a budget while a source outside it uses another.
    /// </summary>
    [Fact]
    public async Task TwoDifferentIPv6AddressesInTheSameSlash56ShareOneSubnetBudgetAndAThirdOutsideItDoesNot()
    {
        TokenBucketDnsRateLimiter limiter = CreateLimiter(
            new DnsRateLimitOptions
            {
                Enable = true,
                SubnetUdpQueryLimit = 2,
                SubnetSampleWindow = TimeSpan.FromHours(1),
                SubnetTruncatePercentage = 0,
            }
        );

        Assert.Equal(
            DnsSubnetRateLimitDecisionEnum.Allow,
            await limiter.CheckSubnetLimitAsync(Ipv6ClientA, isUdp: true)
        );
        Assert.Equal(
            DnsSubnetRateLimitDecisionEnum.Allow,
            await limiter.CheckSubnetLimitAsync(Ipv6ClientB, isUdp: true)
        );
        Assert.Equal(
            DnsSubnetRateLimitDecisionEnum.Drop,
            await limiter.CheckSubnetLimitAsync(Ipv6ClientA, isUdp: true)
        );

        // 2001:db8:1::1 falls outside 2001:db8:0::/56, so it is bucketed independently.
        Assert.Equal(
            DnsSubnetRateLimitDecisionEnum.Allow,
            await limiter.CheckSubnetLimitAsync(Ipv6ClientOtherSubnet, isUdp: true)
        );
    }

    /// <summary>
    ///     Checks that the configured percentage divides excess UDP queries between truncation and
    ///     dropping.
    /// </summary>
    [Fact]
    public async Task OverLimitUdpQueriesSplitBetweenTruncatedAndDroppedByTheConfiguredPercentage()
    {
        // A fixed random source makes the split deterministic: 0.3 is below the 50% cutoff
        // (truncated), 0.7 above it (dropped).
        Queue<double> randomValues = new([0.3, 0.7]);
        TokenBucketDnsRateLimiter limiter = CreateLimiter(
            new DnsRateLimitOptions
            {
                Enable = true,
                SubnetUdpQueryLimit = 0,
                SubnetSampleWindow = TimeSpan.FromHours(1),
                SubnetTruncatePercentage = 50,
            },
            randomSource: () => randomValues.Dequeue()
        );

        Assert.Equal(
            DnsSubnetRateLimitDecisionEnum.RespondTruncated,
            await limiter.CheckSubnetLimitAsync(ClientA, isUdp: true)
        );
        Assert.Equal(
            DnsSubnetRateLimitDecisionEnum.Drop,
            await limiter.CheckSubnetLimitAsync(ClientA, isUdp: true)
        );
    }

    /// <summary>
    ///     Checks that surplus TCP queries are dropped even when truncation is configured for UDP.
    /// </summary>
    [Fact]
    public async Task OverLimitTcpQueriesAreAlwaysDroppedNeverTruncated()
    {
        // Truncating to force a TCP retry means nothing to a client already on TCP (see
        // DnsSubnetRateLimitDecisionEnum.RespondTruncated).
        TokenBucketDnsRateLimiter limiter = CreateLimiter(
            new DnsRateLimitOptions
            {
                Enable = true,
                SubnetTcpQueryLimit = 0,
                SubnetSampleWindow = TimeSpan.FromHours(1),
                SubnetTruncatePercentage = 100,
            }
        );

        Assert.Equal(
            DnsSubnetRateLimitDecisionEnum.Drop,
            await limiter.CheckSubnetLimitAsync(ClientA, isUdp: false)
        );
    }

    /// <summary>Checks that an allowlisted prefix remains exempt from subnet limits.</summary>
    [Fact]
    public async Task AllowlistedCidrBypassesTheSubnetCheckEntirely()
    {
        TokenBucketDnsRateLimiter limiter = CreateLimiter(
            new DnsRateLimitOptions
            {
                Enable = true,
                SubnetUdpQueryLimit = 1,
                SubnetSampleWindow = TimeSpan.FromHours(1),
                SubnetBypassCidrs = ["203.0.113.0/24"],
            }
        );

        for (int i = 0; i < 10; i++)
            Assert.Equal(
                DnsSubnetRateLimitDecisionEnum.Allow,
                await limiter.CheckSubnetLimitAsync(ClientA, isUdp: true)
            );
    }

    /// <summary>
    ///     Checks that a mapped IPv4 prefix exempts the same hosts as its plain IPv4 form.
    /// </summary>
    [Fact]
    public async Task AnIPv4MappedBypassCidrCoversTheSameHostsAsTheIPv4Form()
    {
        TokenBucketDnsRateLimiter limiter = CreateLimiter(
            new DnsRateLimitOptions
            {
                Enable = true,
                SubnetUdpQueryLimit = 1,
                SubnetSampleWindow = TimeSpan.FromHours(1),
                SubnetTruncatePercentage = 0,
                SubnetBypassCidrs = ["::ffff:203.0.113.0/120"],
            }
        );

        for (int i = 0; i < 10; i++)
            Assert.Equal(
                DnsSubnetRateLimitDecisionEnum.Allow,
                await limiter.CheckSubnetLimitAsync(ClientA, isUdp: true)
            );

        // A different /24 is not covered, so its second query is over the limit of 1.
        IPAddress other = IPAddress.Parse("198.51.100.5");
        await limiter.CheckSubnetLimitAsync(other, isUdp: true);
        Assert.Equal(
            DnsSubnetRateLimitDecisionEnum.Drop,
            await limiter.CheckSubnetLimitAsync(other, isUdp: true)
        );
    }

    /// <summary>Checks that a full subnet table allows traffic from a new subnet.</summary>
    [Fact]
    public async Task FailsOpenOnceTheSubnetTrackingTableIsFull()
    {
        TokenBucketDnsRateLimiter limiter = CreateLimiter(
            new DnsRateLimitOptions
            {
                Enable = true,
                SubnetUdpQueryLimit = 0,
                SubnetSampleWindow = TimeSpan.FromHours(1),
                SubnetTruncatePercentage = 0,
                MaxTrackedClients = 1,
            }
        );

        // ClientA's /24 takes the one subnet slot and is over its limit of 0 at once.
        Assert.Equal(
            DnsSubnetRateLimitDecisionEnum.Drop,
            await limiter.CheckSubnetLimitAsync(ClientA, isUdp: true)
        );

        // A second /24 would need a second slot, so it is let through, as TryAcquireAsync does
        // for a full per-IP table.
        Assert.Equal(
            DnsSubnetRateLimitDecisionEnum.Allow,
            await limiter.CheckSubnetLimitAsync(ClientOtherSubnet, isUdp: true)
        );
    }

    /// <summary>Checks that cleanup removes stale subnet windows and keeps active ones.</summary>
    [Fact]
    public void CleanupServiceSweepsStaleSubnetWindowsOnly()
    {
        TokenBucketDnsRateLimiter limiter = CreateLimiter(
            new DnsRateLimitOptions { Enable = true }
        );

        IPAddress staleSubnetKey = IPAddress.Parse("203.0.113.0");
        IPAddress freshSubnetKey = IPAddress.Parse("198.51.100.0");

        limiter.SubnetWindows[staleSubnetKey] = new TokenBucketDnsRateLimiter.SubnetWindow(0)
        {
            LastTouchedUtc = DateTimeOffset.UtcNow - TimeSpan.FromHours(1),
        };
        limiter.SubnetWindows[freshSubnetKey] = new TokenBucketDnsRateLimiter.SubnetWindow(0)
        {
            LastTouchedUtc = DateTimeOffset.UtcNow,
        };

        DnsRateLimitCleanupService cleanup = new(
            limiter,
            Options.Create(
                new DnsRateLimitOptions
                {
                    Enable = true,
                    TrackedClientExpiry = TimeSpan.FromMinutes(5),
                }
            )
        );

        cleanup.Sweep();

        Assert.False(limiter.SubnetWindows.ContainsKey(staleSubnetKey));
        Assert.True(limiter.SubnetWindows.ContainsKey(freshSubnetKey));
    }

    /// <summary>
    ///     Checks that spending subnet budget does not change per-address token accounting.
    /// </summary>
    [Fact]
    public async Task ThePerIpTokenBucketLayerIsCompletelyUnaffectedByTheSubnetLayer()
    {
        // The two layers share the class and the options but no state: exhausting one must not
        // affect the other.
        TokenBucketDnsRateLimiter limiter = CreateLimiter(
            new DnsRateLimitOptions
            {
                Enable = true,
                BurstSize = 5,
                QueriesPerSecond = 0,
                SubnetUdpQueryLimit = 0,
                SubnetSampleWindow = TimeSpan.FromHours(1),
                SubnetTruncatePercentage = 0,
            }
        );

        // Exhaust ClientA's subnet budget first.
        Assert.Equal(
            DnsSubnetRateLimitDecisionEnum.Drop,
            await limiter.CheckSubnetLimitAsync(ClientA, isUdp: true)
        );

        // The per-IP bucket is untouched, so it still grants its full burst.
        for (int i = 0; i < 5; i++)
            Assert.True(await limiter.TryAcquireAsync(ClientA));
        Assert.False(await limiter.TryAcquireAsync(ClientA));

        // And the reverse: exhausting the per-IP bucket leaves the subnet window as it was.
        Assert.Equal(
            DnsSubnetRateLimitDecisionEnum.Drop,
            await limiter.CheckSubnetLimitAsync(ClientA, isUdp: true)
        );
    }

    /// <summary>
    ///     This method is the bypass match as it parsed the entry text on every query. It is the
    ///     reference the parsed-once bypass list must equal.
    /// </summary>
    private static bool ReferenceIsBypassed(IPAddress address, List<string> bypassCidrs)
    {
        foreach (string entry in bypassCidrs)
        {
            int slashIndex = entry.IndexOf('/');

            if (slashIndex < 0)
                continue;

            if (
                !IPAddress.TryParse(entry.AsSpan(0, slashIndex), out IPAddress network)
                || !byte.TryParse(entry.AsSpan(slashIndex + 1), out byte prefixLength)
            )
                continue;

            if (network.IsIPv4MappedToIPv6 && prefixLength >= 96)
                prefixLength -= 96;

            network = Ninlil.Dns.Common.Net.ClientAddress.Normalize(network);

            if (network.AddressFamily != address.AddressFamily)
                continue;

            byte[] bytes = address.GetAddressBytes();
            int fullBytes = prefixLength / 8;
            int remainderBits = prefixLength % 8;

            for (int i = 0; i < bytes.Length; i++)
                if (i < fullBytes)
                    continue;
                else if (i == fullBytes && remainderBits > 0)
                    bytes[i] &= (byte)(0xFF << (8 - remainderBits));
                else
                    bytes[i] = 0;

            if (Equals(new IPAddress(bytes), network))
                return true;
        }

        return false;
    }

    /// <summary>
    ///     Compares compiled bypass matching with parsing the equivalent entries on each query.
    /// </summary>
    [Fact]
    public async Task EveryBypassEntryForm_GivesTheSameAnswerAsParsingPerQuery()
    {
        List<string> entries =
        [
            "203.0.113.0/24",
            "203.0.113.5/24",
            "10.0.0.0/8",
            "0.0.0.0/0",
            "192.0.2.0/33",
            "192.0.2.0/40",
            "::ffff:198.51.100.0/120",
            "::ffff:198.51.100.0/24",
            "2001:db8::/32",
            "2001:db8::1/32",
            "fd00::/8",
            "::/0",
            "203.0.113.7",
            "junk/24",
            "10.0.0.0/999",
            "/8",
            "10.0.0.0/",
        ];
        string[] addresses =
        [
            "203.0.113.9",
            "203.0.114.9",
            "10.9.9.9",
            "11.0.0.1",
            "192.0.2.5",
            "198.51.100.77",
            "198.51.101.77",
            "2001:db8::5",
            "2001:db9::5",
            "fd12::1",
            "fe80::1",
            "::1",
        ];

        foreach (string text in addresses)
        {
            IPAddress address = IPAddress.Parse(text);

            // A fresh limiter per address, with a subnet limit of 0: a query is dropped unless
            // the bypass list lets it skip the subnet layer.
            TokenBucketDnsRateLimiter limiter = CreateLimiter(
                new DnsRateLimitOptions
                {
                    Enable = true,
                    SubnetUdpQueryLimit = 0,
                    SubnetSampleWindow = TimeSpan.FromHours(1),
                    SubnetTruncatePercentage = 0,
                    SubnetBypassCidrs = entries,
                }
            );

            DnsSubnetRateLimitDecisionEnum expected = ReferenceIsBypassed(address, entries)
                ? DnsSubnetRateLimitDecisionEnum.Allow
                : DnsSubnetRateLimitDecisionEnum.Drop;

            Assert.True(
                expected == await limiter.CheckSubnetLimitAsync(address, isUdp: true),
                $"address {text}"
            );
        }
    }

    /// <summary>
    ///     Checks that an invalid bypass entry matches nothing while valid entries still apply.
    /// </summary>
    [Fact]
    public async Task AMalformedBypassEntry_MatchesNothingAndDoesNotStopTheOthers()
    {
        TokenBucketDnsRateLimiter limiter = CreateLimiter(
            new DnsRateLimitOptions
            {
                Enable = true,
                SubnetUdpQueryLimit = 0,
                SubnetSampleWindow = TimeSpan.FromHours(1),
                SubnetTruncatePercentage = 0,
                SubnetBypassCidrs = ["not a network", "300.1.1.1/8", "203.0.113.0/24"],
            }
        );

        Assert.Equal(
            DnsSubnetRateLimitDecisionEnum.Allow,
            await limiter.CheckSubnetLimitAsync(ClientA, isUdp: true)
        );
        Assert.Equal(
            DnsSubnetRateLimitDecisionEnum.Drop,
            await limiter.CheckSubnetLimitAsync(IPAddress.Parse("198.51.100.5"), isUdp: true)
        );
    }

    /// <summary>
    ///     Checks that tracking counters reflect both tables and return to zero after cleanup.
    /// </summary>
    [Fact]
    public async Task TheCountersFollowTheTablesAndReturnToZeroAfterTheCleanupRemovesEveryEntry()
    {
        TokenBucketDnsRateLimiter limiter = CreateLimiter(
            new DnsRateLimitOptions { Enable = true, SubnetSampleWindow = TimeSpan.FromHours(1) }
        );

        IPAddress[] clients =
        [
            IPAddress.Parse("203.0.113.1"),
            IPAddress.Parse("203.0.113.2"),
            IPAddress.Parse("198.51.100.1"),
        ];

        foreach (IPAddress client in clients)
        {
            await limiter.TryAcquireAsync(client);
            await limiter.CheckSubnetLimitAsync(client, isUdp: true);
        }

        // A repeat query from a known address adds nothing.
        await limiter.TryAcquireAsync(clients[0]);

        Assert.Equal(3, limiter.TrackedClientCount);
        Assert.Equal(2, limiter.TrackedSubnetCount);
        Assert.Equal(3, limiter.Buckets.Count);
        Assert.Equal(2, limiter.SubnetWindows.Count);

        // Age every entry past the expiry, under the lock the limiter and the cleanup use.
        foreach (TokenBucketDnsRateLimiter.Bucket bucket in limiter.Buckets.Values)
            lock (bucket)
                bucket.LastTouchedUtc = DateTimeOffset.UtcNow - TimeSpan.FromHours(1);

        foreach (TokenBucketDnsRateLimiter.SubnetWindow window in limiter.SubnetWindows.Values)
            lock (window)
                window.LastTouchedUtc = DateTimeOffset.UtcNow - TimeSpan.FromHours(1);

        new DnsRateLimitCleanupService(
            limiter,
            Options.Create(
                new DnsRateLimitOptions
                {
                    Enable = true,
                    TrackedClientExpiry = TimeSpan.FromMinutes(5),
                }
            )
        ).Sweep();

        Assert.Empty(limiter.Buckets);
        Assert.Empty(limiter.SubnetWindows);
        Assert.Equal(0, limiter.TrackedClientCount);
        Assert.Equal(0, limiter.TrackedSubnetCount);

        // The freed slots are usable again.
        Assert.True(await limiter.TryAcquireAsync(clients[0]));
        Assert.Equal(1, limiter.TrackedClientCount);
    }

    /// <summary>
    ///     Checks that concurrent requests from new sources stay within the tracking cap.
    /// </summary>
    [Fact]
    public async Task ConcurrentFirstQueriesFromManyAddresses_NeverPassTheTrackedClientCap()
    {
        TokenBucketDnsRateLimiter limiter = CreateLimiter(
            new DnsRateLimitOptions
            {
                Enable = true,
                BurstSize = 1,
                QueriesPerSecond = 0,
                MaxTrackedClients = 8,
            }
        );

        await Parallel.ForEachAsync(
            Enumerable.Range(1, 200),
            new ParallelOptions { MaxDegreeOfParallelism = 16 },
            async (index, stoppingToken) =>
                await limiter.TryAcquireAsync(IPAddress.Parse($"203.0.113.{index}"), stoppingToken)
        );

        Assert.Equal(8, limiter.Buckets.Count);
        Assert.Equal(8, limiter.TrackedClientCount);
    }
}
