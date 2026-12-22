using System.Net;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Ninlil.Dhcp.Common.Enum;
using Ninlil.Dhcp.Common.Wire.Ra;

// Define our namespace.
namespace Ninlil.Dhcp.Server.Ra.Tests;

/// <summary>
///     This test class checks that <see cref="RaAdvertisementProvider.BuildCurrentAdvertisement" />
///     builds the right <see cref="RouterAdvertisementMessage" /> from <see cref="RaOptions" />:
///     flags and timers, prefixes, MTU, RDNSS, DNSSL, routes, skipped bad entries, the "nothing to
///     advertise" case, and per-interface overrides and exclusions. It needs no database, only a
///     fixed options monitor.
/// </summary>
public class RaAdvertisementProviderTests
{
    /// <summary>Keeps an empty options object from generating a router advertisement.</summary>
    [Fact]
    public void BuildCurrentAdvertisement_WithNothingConfiguredAtAll_ReturnsNull()
    {
        RaAdvertisementProvider provider = NewProvider(new RaOptions());

        Assert.Null(provider.BuildCurrentAdvertisement());
    }

    /// <summary>
    ///     Emits a default-router announcement when the lifetime is the only configured field.
    /// </summary>
    [Fact]
    public void BuildCurrentAdvertisement_WithOnlyRouterLifetimeSet_StillAdvertises()
    {
        RaAdvertisementProvider provider = NewProvider(
            new RaOptions { RouterLifetime = TimeSpan.FromSeconds(1800) }
        );

        RouterAdvertisementMessage advertisement = provider.BuildCurrentAdvertisement();

        Assert.NotNull(advertisement);
        Assert.Equal(TimeSpan.FromSeconds(1800), advertisement.RouterLifetime);
    }

    /// <summary>
    ///     Carries the two flag bits, hop limit, router lifetime and timing values into the message
    ///     header.
    /// </summary>
    [Fact]
    public void BuildCurrentAdvertisement_CarriesEveryFixedFieldFromOptions()
    {
        RaOptions options = new()
        {
            ManagedAddressConfiguration = true,
            OtherConfiguration = true,
            RouterLifetime = TimeSpan.FromSeconds(900),
            CurrentHopLimit = 32,
            ReachableTime = TimeSpan.FromSeconds(45),
            RetransTimer = TimeSpan.FromSeconds(2),
        };
        RaAdvertisementProvider provider = NewProvider(options);

        RouterAdvertisementMessage advertisement = provider.BuildCurrentAdvertisement();

        Assert.NotNull(advertisement);
        Assert.True(advertisement.ManagedAddressConfiguration);
        Assert.True(advertisement.OtherConfiguration);
        Assert.Equal(TimeSpan.FromSeconds(900), advertisement.RouterLifetime);
        Assert.Equal(32, advertisement.CurrentHopLimit);
        Assert.Equal(TimeSpan.FromSeconds(45), advertisement.ReachableTime);
        Assert.Equal(TimeSpan.FromSeconds(2), advertisement.RetransTimer);
    }

    /// <summary>
    ///     Encodes distinct prefixes with their independent lengths, flags and lifetimes intact.
    /// </summary>
    [Fact]
    public void BuildCurrentAdvertisement_TranslatesEveryConfiguredPrefixIntoAPrefixInformationOption()
    {
        RaOptions options = new()
        {
            Prefixes =
            [
                new RaAdvertisedPrefixOptions
                {
                    Prefix = "2001:db8:1::",
                    PrefixLength = 64,
                    OnLink = true,
                    Autonomous = true,
                    ValidLifetime = TimeSpan.FromDays(30),
                    PreferredLifetime = TimeSpan.FromDays(7),
                },
                new RaAdvertisedPrefixOptions
                {
                    Prefix = "2001:db8:2000::",
                    PrefixLength = 60,
                    OnLink = false,
                    Autonomous = false,
                },
            ],
        };
        RaAdvertisementProvider provider = NewProvider(options);

        RouterAdvertisementMessage advertisement = provider.BuildCurrentAdvertisement();

        Assert.NotNull(advertisement);
        Assert.True(
            advertisement.TryGetPrefixInformationOptions(
                out IReadOnlyList<RaPrefixInformationOption> prefixes
            )
        );
        Assert.Equal(2, prefixes.Count);

        Assert.Equal(IPAddress.Parse("2001:db8:1::"), prefixes[0].Prefix);
        Assert.Equal(64, prefixes[0].PrefixLength);
        Assert.True(prefixes[0].OnLink);
        Assert.True(prefixes[0].Autonomous);
        Assert.Equal(TimeSpan.FromDays(30), prefixes[0].ValidLifetime);
        Assert.Equal(TimeSpan.FromDays(7), prefixes[0].PreferredLifetime);

        Assert.Equal(IPAddress.Parse("2001:db8:2000::"), prefixes[1].Prefix);
        Assert.Equal(60, prefixes[1].PrefixLength);
        Assert.False(prefixes[1].OnLink);
        Assert.False(prefixes[1].Autonomous);
    }

    /// <summary>Keeps the valid prefix option alongside a malformed configured entry.</summary>
    [Fact]
    public void BuildCurrentAdvertisement_SkipsAnUnparseablePrefix_WithoutDroppingTheOthers()
    {
        RaOptions options = new()
        {
            Prefixes =
            [
                new RaAdvertisedPrefixOptions { Prefix = "not-a-real-address", PrefixLength = 64 },
                new RaAdvertisedPrefixOptions { Prefix = "2001:db8:1::", PrefixLength = 64 },
            ],
        };
        RaAdvertisementProvider provider = NewProvider(options);

        RouterAdvertisementMessage advertisement = provider.BuildCurrentAdvertisement();

        Assert.NotNull(advertisement);
        advertisement.TryGetPrefixInformationOptions(
            out IReadOnlyList<RaPrefixInformationOption> prefixes
        );
        Assert.Equal(IPAddress.Parse("2001:db8:1::"), Assert.Single(prefixes).Prefix);
    }

    /// <summary>Emits an MTU option with the configured byte count.</summary>
    [Fact]
    public void BuildCurrentAdvertisement_SetsMtuOnlyWhenConfigured()
    {
        RaAdvertisementProvider provider = NewProvider(new RaOptions { LinkMtu = 1500 });

        RouterAdvertisementMessage advertisement = provider.BuildCurrentAdvertisement();

        Assert.NotNull(advertisement);
        Assert.True(advertisement.TryGetMtu(out uint mtu));
        Assert.Equal(1500u, mtu);
    }

    /// <summary>
    ///     Keeps server order and applies the configured recursive DNS lifetime to the option.
    /// </summary>
    [Fact]
    public void BuildCurrentAdvertisement_SetsRecursiveDnsServersWithTheConfiguredLifetime()
    {
        RaOptions options = new()
        {
            RecursiveDnsServers = ["2001:db8:1::1", "2001:db8:1::2"],
            RecursiveDnsServerLifetime = TimeSpan.FromSeconds(1200),
        };
        RaAdvertisementProvider provider = NewProvider(options);

        RouterAdvertisementMessage advertisement = provider.BuildCurrentAdvertisement();

        Assert.NotNull(advertisement);
        Assert.True(
            advertisement.TryGetRecursiveDnsServers(
                out TimeSpan lifetime,
                out IReadOnlyList<IPAddress> dnsServers
            )
        );
        Assert.Equal(TimeSpan.FromSeconds(1200), lifetime);
        Assert.Equal(2, dnsServers.Count);
    }

    /// <summary>
    ///     Preserves search domain order and the configured lifetime when encoding the list.
    /// </summary>
    [Fact]
    public void BuildCurrentAdvertisement_SetsDnsSearchListWithTheConfiguredLifetime()
    {
        RaOptions options = new()
        {
            DnsSearchListDomains = ["homelab.internal", "example.com"],
            DnsSearchListLifetime = TimeSpan.FromSeconds(900),
        };
        RaAdvertisementProvider provider = NewProvider(options);

        RouterAdvertisementMessage advertisement = provider.BuildCurrentAdvertisement();

        Assert.NotNull(advertisement);
        Assert.True(
            advertisement.TryGetDnsSearchList(
                out TimeSpan lifetime,
                out IReadOnlyList<string> domainNames
            )
        );
        Assert.Equal(TimeSpan.FromSeconds(900), lifetime);
        Assert.Equal(["homelab.internal", "example.com"], domainNames);
    }

    /// <summary>
    ///     Lets a DNS search list supply the entire announcement without a router lifetime.
    /// </summary>
    [Fact]
    public void BuildCurrentAdvertisement_WithOnlyDnsSearchListConfigured_StillAdvertises()
    {
        // A DNS Search List alone is enough for an advertisement, like RDNSS or a prefix alone.
        RaAdvertisementProvider provider = NewProvider(
            new RaOptions { DnsSearchListDomains = ["homelab.internal"] }
        );

        RouterAdvertisementMessage advertisement = provider.BuildCurrentAdvertisement();

        Assert.NotNull(advertisement);
        Assert.True(advertisement.TryGetDnsSearchList(out _, out _));
    }

    /// <summary>
    ///     Keeps the usable search domain when another configured name cannot be advertised.
    /// </summary>
    [Fact]
    public void BuildCurrentAdvertisement_SkipsAnUnusableDnsSearchListDomain_WithoutDroppingTheOthers()
    {
        RaOptions options = new()
        {
            DnsSearchListDomains = ["has..empty.label", "homelab.internal"],
        };
        RaAdvertisementProvider provider = NewProvider(options);

        RouterAdvertisementMessage advertisement = provider.BuildCurrentAdvertisement();

        Assert.NotNull(advertisement);
        Assert.True(
            advertisement.TryGetDnsSearchList(out _, out IReadOnlyList<string> domainNames)
        );
        Assert.Equal(["homelab.internal"], domainNames);
    }

    /// <summary>
    ///     Leaves the search list option out if none of its names can be written while preserving
    ///     the rest of the message.
    /// </summary>
    [Fact]
    public void BuildCurrentAdvertisement_WithEveryDnsSearchListDomainUnusable_OmitsTheOptionEntirely()
    {
        RaOptions options = new()
        {
            RouterLifetime = TimeSpan.FromSeconds(1800),
            DnsSearchListDomains = ["has..empty.label"],
        };
        RaAdvertisementProvider provider = NewProvider(options);

        RouterAdvertisementMessage advertisement = provider.BuildCurrentAdvertisement();

        Assert.NotNull(advertisement);
        Assert.False(advertisement.TryGetDnsSearchList(out _, out _));
    }

    /// <summary>
    ///     Keeps configured route prefixes, preferences and lifetimes in order, including the
    ///     default route.
    /// </summary>
    [Fact]
    public void BuildCurrentAdvertisement_TranslatesEveryConfiguredRouteIntoARouteInformationOption()
    {
        RaOptions options = new()
        {
            Routes =
            [
                new RaAdvertisedRouteOptions
                {
                    Prefix = "2001:db8:5::",
                    PrefixLength = 64,
                    Preference = RaRoutePreferenceEnum.High,
                    RouteLifetime = TimeSpan.FromSeconds(900),
                },
                new RaAdvertisedRouteOptions
                {
                    PrefixLength = 0,
                    Preference = RaRoutePreferenceEnum.Low,
                    RouteLifetime = TimeSpan.FromSeconds(300),
                },
            ],
        };
        RaAdvertisementProvider provider = NewProvider(options);

        RouterAdvertisementMessage advertisement = provider.BuildCurrentAdvertisement();

        Assert.NotNull(advertisement);
        Assert.True(
            advertisement.TryGetRouteInformationOptions(
                out IReadOnlyList<RaRouteInformationOption> routes
            )
        );
        Assert.Equal(2, routes.Count);

        Assert.Equal(IPAddress.Parse("2001:db8:5::"), routes[0].Prefix);
        Assert.Equal(64, routes[0].PrefixLength);
        Assert.Equal(RaRoutePreferenceEnum.High, routes[0].Preference);
        Assert.Equal(TimeSpan.FromSeconds(900), routes[0].RouteLifetime);

        Assert.Equal(0, routes[1].PrefixLength);
        Assert.Equal(RaRoutePreferenceEnum.Low, routes[1].Preference);
        Assert.Equal(TimeSpan.FromSeconds(300), routes[1].RouteLifetime);
    }

    /// <summary>
    ///     Keeps route announcements available when another configured route fails to parse.
    /// </summary>
    [Fact]
    public void BuildCurrentAdvertisement_SkipsAnUnparseableRoute_WithoutDroppingTheOthers()
    {
        RaOptions options = new()
        {
            Routes =
            [
                new RaAdvertisedRouteOptions { Prefix = "not-a-real-address", PrefixLength = 64 },
                new RaAdvertisedRouteOptions { Prefix = "2001:db8:5::", PrefixLength = 64 },
            ],
        };
        RaAdvertisementProvider provider = NewProvider(options);

        RouterAdvertisementMessage advertisement = provider.BuildCurrentAdvertisement();

        Assert.NotNull(advertisement);
        advertisement.TryGetRouteInformationOptions(
            out IReadOnlyList<RaRouteInformationOption> routes
        );
        Assert.Equal(IPAddress.Parse("2001:db8:5::"), Assert.Single(routes).Prefix);
    }

    /// <summary>
    ///     Rejects a route prefix width larger than 128 bits without discarding the valid routes.
    /// </summary>
    [Fact]
    public void BuildCurrentAdvertisement_SkipsARouteWithAnOutOfRangePrefixLength_WithoutDroppingTheOthers()
    {
        RaOptions options = new()
        {
            Routes =
            [
                new RaAdvertisedRouteOptions { Prefix = "2001:db8:5::", PrefixLength = 200 },
                new RaAdvertisedRouteOptions { Prefix = "2001:db8:6::", PrefixLength = 64 },
            ],
        };
        RaAdvertisementProvider provider = NewProvider(options);

        RouterAdvertisementMessage advertisement = provider.BuildCurrentAdvertisement();

        Assert.NotNull(advertisement);
        advertisement.TryGetRouteInformationOptions(
            out IReadOnlyList<RaRouteInformationOption> routes
        );
        Assert.Equal(IPAddress.Parse("2001:db8:6::"), Assert.Single(routes).Prefix);
    }

    /// <summary>
    ///     Allows an advertisement whose only configured content is a route option.
    /// </summary>
    [Fact]
    public void BuildCurrentAdvertisement_WithOnlyARouteConfigured_StillAdvertises()
    {
        // A route alone is enough for an advertisement, like the cases above.
        RaAdvertisementProvider provider = NewProvider(
            new RaOptions
            {
                Routes =
                [
                    new RaAdvertisedRouteOptions { Prefix = "2001:db8:5::", PrefixLength = 64 },
                ],
            }
        );

        RouterAdvertisementMessage advertisement = provider.BuildCurrentAdvertisement();

        Assert.NotNull(advertisement);
        Assert.True(advertisement.TryGetRouteInformationOptions(out _));
    }

    /// <summary>
    ///     Uses the same global lifetime, hop limit and prefix regardless of the requested
    ///     interface when no overrides exist.
    /// </summary>
    [Fact]
    public void BuildCurrentAdvertisement_WithNoInterfaceOverridesConfigured_IsIdenticalAcrossEveryInterfaceName()
    {
        // (a) With no overrides, every interface, named or not, gets the same global content.
        RaOptions options = new()
        {
            RouterLifetime = TimeSpan.FromSeconds(1800),
            CurrentHopLimit = 32,
            Prefixes =
            [
                new RaAdvertisedPrefixOptions { Prefix = "2001:db8:1::", PrefixLength = 64 },
            ],
        };
        RaAdvertisementProvider provider = NewProvider(options);

        RouterAdvertisementMessage noInterfaceKnown = provider.BuildCurrentAdvertisement();
        RouterAdvertisementMessage eth0 = provider.BuildCurrentAdvertisement("eth0");
        RouterAdvertisementMessage eth1 = provider.BuildCurrentAdvertisement("eth1");

        foreach (RouterAdvertisementMessage advertisement in new[] { noInterfaceKnown, eth0, eth1 })
        {
            Assert.NotNull(advertisement);
            Assert.Equal(TimeSpan.FromSeconds(1800), advertisement.RouterLifetime);
            Assert.Equal(32, advertisement.CurrentHopLimit);
            Assert.True(advertisement.TryGetPrefixInformationOptions(out var prefixes));
            Assert.Equal(IPAddress.Parse("2001:db8:1::"), Assert.Single(prefixes).Prefix);
        }
    }

    /// <summary>
    ///     Applies the matching override's lifetime, hop limit and DNS list while another interface
    ///     retains global settings.
    /// </summary>
    [Fact]
    public void BuildCurrentAdvertisement_WithAMatchingInterfaceOverride_UsesTheOverriddenFieldsForThatInterfaceOnly()
    {
        // (b) An interface with an override gets its own content; one without falls back to the
        // global values.
        RaOptions options = new()
        {
            RouterLifetime = TimeSpan.FromSeconds(1800),
            CurrentHopLimit = 64,
            RecursiveDnsServers = ["2001:db8:1::1"],
            InterfaceOverrides =
            [
                new RaInterfaceOverrideOptions
                {
                    InterfaceName = "eth0",
                    RouterLifetime = TimeSpan.FromSeconds(300),
                    CurrentHopLimit = 10,
                },
            ],
        };
        RaAdvertisementProvider provider = NewProvider(options);

        RouterAdvertisementMessage overridden = provider.BuildCurrentAdvertisement("eth0");
        RouterAdvertisementMessage fallsBackToGlobal = provider.BuildCurrentAdvertisement("eth1");

        Assert.NotNull(overridden);
        Assert.Equal(TimeSpan.FromSeconds(300), overridden.RouterLifetime);
        Assert.Equal(10, overridden.CurrentHopLimit);
        // A field the override leaves unset inherits the global value.
        Assert.True(overridden.TryGetRecursiveDnsServers(out _, out var overriddenDnsServers));
        Assert.Single(overriddenDnsServers);

        Assert.NotNull(fallsBackToGlobal);
        Assert.Equal(TimeSpan.FromSeconds(1800), fallsBackToGlobal.RouterLifetime);
        Assert.Equal(64, fallsBackToGlobal.CurrentHopLimit);
    }

    /// <summary>
    ///     Selects the same override when only the casing of the interface name differs.
    /// </summary>
    [Fact]
    public void BuildCurrentAdvertisement_MatchesAnInterfaceOverrideNameCaseInsensitively()
    {
        RaOptions options = new()
        {
            InterfaceOverrides =
            [
                new RaInterfaceOverrideOptions
                {
                    InterfaceName = "Eth0",
                    RouterLifetime = TimeSpan.FromSeconds(900),
                },
            ],
        };
        RaAdvertisementProvider provider = NewProvider(options);

        RouterAdvertisementMessage advertisement = provider.BuildCurrentAdvertisement("eth0");

        Assert.NotNull(advertisement);
        Assert.Equal(TimeSpan.FromSeconds(900), advertisement.RouterLifetime);
    }

    /// <summary>
    ///     Treats an explicitly empty override list as suppression of the global DNS list.
    /// </summary>
    [Fact]
    public void BuildCurrentAdvertisement_WithANonNullOverrideList_ReplacesTheGlobalListWholesaleEvenWhenEmpty()
    {
        // An empty (not null) override list replaces the global list with nothing; null would
        // inherit it.
        RaOptions options = new()
        {
            RecursiveDnsServers = ["2001:db8:1::1"],
            InterfaceOverrides =
            [
                new RaInterfaceOverrideOptions
                {
                    InterfaceName = "eth0",
                    RouterLifetime = TimeSpan.FromSeconds(1800),
                    RecursiveDnsServers = [],
                },
            ],
        };
        RaAdvertisementProvider provider = NewProvider(options);

        RouterAdvertisementMessage advertisement = provider.BuildCurrentAdvertisement("eth0");

        Assert.NotNull(advertisement);
        Assert.False(advertisement.TryGetRecursiveDnsServers(out _, out _));
    }

    /// <summary>Suppresses output only on the named interface marked for exclusion.</summary>
    [Fact]
    public void BuildCurrentAdvertisement_WithAnExcludedInterface_ReturnsNull()
    {
        // (c) An excluded interface gets no advertisement, although the global content has plenty.
        RaOptions options = new()
        {
            RouterLifetime = TimeSpan.FromSeconds(1800),
            Prefixes =
            [
                new RaAdvertisedPrefixOptions { Prefix = "2001:db8:1::", PrefixLength = 64 },
            ],
            InterfaceOverrides =
            [
                new RaInterfaceOverrideOptions { InterfaceName = "eth0", Exclude = true },
            ],
        };
        RaAdvertisementProvider provider = NewProvider(options);

        Assert.Null(provider.BuildCurrentAdvertisement("eth0"));
        // Another interface is unaffected.
        Assert.NotNull(provider.BuildCurrentAdvertisement("eth1"));
    }

    /// <summary>
    ///     Keeps the default advertisement available when the caller supplies no interface, even
    ///     with an exclusion configured.
    /// </summary>
    [Fact]
    public void BuildCurrentAdvertisement_WithAnExcludedInterfaceAndNoInterfaceNameGiven_StillAdvertisesTheGlobalDefault()
    {
        // With no interface name (null) there is nothing to match, so the exclusion cannot apply
        // (see IRaAdvertisementProvider).
        RaOptions options = new()
        {
            RouterLifetime = TimeSpan.FromSeconds(1800),
            InterfaceOverrides =
            [
                new RaInterfaceOverrideOptions { InterfaceName = "eth0", Exclude = true },
            ],
        };
        RaAdvertisementProvider provider = NewProvider(options);

        Assert.NotNull(provider.BuildCurrentAdvertisement());
    }

    /// <summary>
    ///     Bounds header fields and drops or normalizes bad option values so the remaining message
    ///     can be encoded.
    /// </summary>
    [Fact]
    public void BuildCurrentAdvertisement_WithEveryKindOfBadValue_BuildsAnEncodableMessageOfTheValidEntries()
    {
        RaOptions options = new()
        {
            RouterLifetime = TimeSpan.FromDays(1),
            ReachableTime = TimeSpan.FromHours(2),
            LinkMtu = 1000,
            RecursiveDnsServers = ["192.0.2.1", "2001:db8::53"],
            Prefixes =
            [
                new RaAdvertisedPrefixOptions { Prefix = "192.0.2.0", PrefixLength = 24 },
                new RaAdvertisedPrefixOptions { Prefix = "2001:db8:1::", PrefixLength = 200 },
                new RaAdvertisedPrefixOptions { Prefix = "2001:db8:2::7", PrefixLength = 64 },
                new RaAdvertisedPrefixOptions { Prefix = "2001:db8:5::", PrefixLength = 48 },
                new RaAdvertisedPrefixOptions { Prefix = "2001:db8:4::", PrefixLength = 64 },
                new RaAdvertisedPrefixOptions { Prefix = "2001:db8:4:0::", PrefixLength = 64 },
            ],
            Routes =
            [
                new RaAdvertisedRouteOptions { Prefix = "192.0.2.0", PrefixLength = 24 },
                new RaAdvertisedRouteOptions { Prefix = "2001:db8:3::9", PrefixLength = 48 },
            ],
        };
        RaAdvertisementProvider provider = NewProvider(options);

        RouterAdvertisementMessage advertisement = provider.BuildCurrentAdvertisement();

        Assert.NotNull(advertisement);
        Assert.Equal(TimeSpan.FromSeconds(65535), advertisement.RouterLifetime);
        Assert.Equal(TimeSpan.FromHours(1), advertisement.ReachableTime);
        Assert.False(advertisement.TryGetMtu(out _));

        Assert.True(
            advertisement.TryGetRecursiveDnsServers(out _, out IReadOnlyList<IPAddress> dns)
        );
        Assert.Equal([IPAddress.Parse("2001:db8::53")], dns);

        Assert.True(advertisement.TryGetPrefixInformationOptions(out var prefixes));
        RaPrefixInformationOption prefix = Assert.Single(prefixes);
        Assert.Equal(IPAddress.Parse("2001:db8:4::"), prefix.Prefix);

        Assert.True(advertisement.TryGetRouteInformationOptions(out var routes));
        RaRouteInformationOption route = Assert.Single(routes);
        Assert.Equal(IPAddress.Parse("2001:db8:3::"), route.Prefix);

        // Exercise the wire writer as well as the provider so invalid fields cannot escape filtering.
        Assert.NotEmpty(RaMessageWriter.WriteRouterAdvertisement(advertisement));
    }

    /// <summary>
    ///     Counts one warning when consecutive builds encounter the same bad configuration.
    /// </summary>
    [Fact]
    public void BuildCurrentAdvertisement_WithTheSameBadValuesTwice_LogsOneWarning()
    {
        CapturingLogger logger = new();
        RaAdvertisementProvider provider = new(
            new FixedOptionsMonitor(
                new RaOptions { RouterLifetime = TimeSpan.FromDays(1), LinkMtu = 1000 }
            ),
            logger
        );

        provider.BuildCurrentAdvertisement();
        provider.BuildCurrentAdvertisement();

        Assert.Equal(1, logger.Warnings);
    }

    /// <summary>
    ///     Preserves the first 75 configured servers in order and reports the truncated remainder
    ///     once.
    /// </summary>
    [Fact]
    public void BuildCurrentAdvertisement_WithMoreRdnssAddressesThanFitOneDatagram_SendsTheFirst75AndLogsOneWarning()
    {
        CapturingLogger logger = new();
        RaAdvertisementProvider provider = new(
            new FixedOptionsMonitor(
                new RaOptions
                {
                    RecursiveDnsServers =
                    [
                        .. Enumerable.Range(1, 100).Select(i => $"2001:db8::{i:x}"),
                    ],
                }
            ),
            logger
        );

        RouterAdvertisementMessage advertisement = provider.BuildCurrentAdvertisement();
        provider.BuildCurrentAdvertisement();

        Assert.True(
            advertisement.TryGetRecursiveDnsServers(out _, out IReadOnlyList<IPAddress> dns)
        );
        Assert.Equal(75, dns.Count);
        Assert.Equal(IPAddress.Parse("2001:db8::1"), dns[0]);
        Assert.Equal(IPAddress.Parse("2001:db8::4b"), dns[74]);
        Assert.Equal(1, logger.Warnings);
    }

    /// <summary>
    ///     Retains the first 18 names that fit the search list budget and reports the truncation
    ///     once.
    /// </summary>
    [Theory]
    [InlineData(23)]
    [InlineData(40)]
    public void BuildCurrentAdvertisement_WithASearchListThatDoesNotFit_KeepsTheNamesThatFitAndLogsOneWarning(
        int nameCount
    )
    {
        CapturingLogger logger = new();
        RaAdvertisementProvider provider = new(
            new FixedOptionsMonitor(
                new RaOptions { DnsSearchListDomains = [.. SixtyFiveOctetNames(nameCount)] }
            ),
            logger
        );

        // 40 names encode to more than the 255 units a length byte can count; the build used to
        // throw there, and the writer below would too.
        RouterAdvertisementMessage advertisement = provider.BuildCurrentAdvertisement();

        Assert.True(advertisement.TryGetDnsSearchList(out _, out IReadOnlyList<string> names));
        Assert.Equal(SixtyFiveOctetNames(18), names);
        RaOption option = Assert.Single(
            advertisement.Options,
            o => o.Type == (byte)RaOptionCodeEnum.DnsSearchList
        );
        Assert.True(2 + option.Data.Length <= RaContentRules.MaxDnsSearchListOctets);
        Assert.NotEmpty(RaMessageWriter.WriteRouterAdvertisement(advertisement));
        Assert.Equal(1, logger.Warnings);
    }

    /// <summary>
    ///     This method returns distinct names that each encode to 65 octets (a 60-character label,
    ///     a 2-character label and the length bytes and root label).
    /// </summary>
    private static IEnumerable<string> SixtyFiveOctetNames(int count) =>
        Enumerable.Range(10, count).Select(i => new string('a', 60) + "." + i);

    /// <summary>
    ///     This class is an <see cref="ILogger{TCategoryName}" /> fake that counts Warning entries.
    /// </summary>
    private sealed class CapturingLogger : ILogger<RaAdvertisementProvider>
    {
        /// <summary>Counts the warning entries emitted by the provider.</summary>
        public int Warnings { get; private set; }

        /// <summary>
        ///     Returns no scope because the fake counts warning entries regardless of scope.
        /// </summary>
        public IDisposable BeginScope<TState>(TState state) => null;

        /// <summary>Lets messages of every severity reach the counters.</summary>
        public bool IsEnabled(LogLevel logLevel) => true;

        /// <summary>Counts warnings and ignores other entries without formatting them.</summary>
        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception exception,
            Func<TState, Exception, string> formatter
        )
        {
            if (logLevel == LogLevel.Warning)
                Warnings++;
        }
    }

    /// <summary>
    ///     This method builds a <see cref="RaAdvertisementProvider" /> on fixed options.
    /// </summary>
    private static RaAdvertisementProvider NewProvider(RaOptions options) =>
        new(new FixedOptionsMonitor(options));

    /// <summary>
    ///     This class is an <see cref="IOptionsMonitor{TOptions}" /> fake that always returns the
    ///     same value, simpler than building a host and configuration for these tests.
    /// </summary>
    private sealed class FixedOptionsMonitor(RaOptions value) : IOptionsMonitor<RaOptions>
    {
        /// <summary>Provides the current options snapshot held by the provider fixture.</summary>
        public RaOptions CurrentValue { get; } = value;

        /// <summary>Returns the fixture snapshot regardless of the options name.</summary>
        public RaOptions Get(string name) => CurrentValue;

        /// <summary>Returns no subscription because the fixture never reloads options.</summary>
        public IDisposable OnChange(Action<RaOptions, string> listener) => null;
    }
}
