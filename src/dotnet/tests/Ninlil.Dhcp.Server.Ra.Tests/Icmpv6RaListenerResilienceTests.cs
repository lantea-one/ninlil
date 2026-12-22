using System.Net;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Ninlil.Dhcp.Common.Control;
using Ninlil.Dhcp.Common.Wire.Ra;
using Ninlil.Dhcp.Protocol.Ra;

// Define our namespace.
namespace Ninlil.Dhcp.Server.Ra.Tests;

/// <summary>
///     This test class checks the parts of <see cref="Icmpv6RaListener" /> that need no raw
///     socket: building an advertisement without letting a provider or encoder failure escape,
///     and deciding which Router Solicitations are accepted.
/// </summary>
public sealed class Icmpv6RaListenerResilienceTests
{
    /// <summary>
    ///     Records the first provider failure at error level and its repeat at debug level while
    ///     producing no datagrams.
    /// </summary>
    [Fact]
    public void TryBuildAdvertisements_WhenTheProviderThrows_ReturnsFalseAndLogsOneError()
    {
        SwitchableProvider provider = new() { Failure = new InvalidOperationException("Bad.") };
        ListLogger logger = new();
        Icmpv6RaListener listener = CreateListener(provider, logger);

        Assert.False(listener.TryBuildAdvertisements("eth0", out IReadOnlyList<byte[]> datagrams));
        Assert.Null(datagrams);

        // The same failure again is only a Debug entry, so a bad setting is not logged every
        // few seconds.
        Assert.False(listener.TryBuildAdvertisements("eth0", out _));
        Assert.Equal(1, logger.Count(LogLevel.Error));
        Assert.Equal(1, logger.Count(LogLevel.Debug));
    }

    /// <summary>
    ///     Rejects an out-of-range header field, then uses a valid message to prove recovery and
    ///     reset the failure log level.
    /// </summary>
    [Fact]
    public void TryBuildAdvertisements_WhenTheEncoderRejectsTheMessage_ReturnsFalse_AndSucceedsOnceFixed()
    {
        SwitchableProvider provider = new()
        {
            Message = new RouterAdvertisementMessage
            {
                RouterLifetime = TimeSpan.FromSeconds(70000),
            },
        };
        ListLogger logger = new();
        Icmpv6RaListener listener = CreateListener(provider, logger);

        Assert.False(listener.TryBuildAdvertisements(null, out IReadOnlyList<byte[]> datagrams));
        Assert.Null(datagrams);
        Assert.Equal(1, logger.Count(LogLevel.Error));

        provider.Message = new RouterAdvertisementMessage
        {
            RouterLifetime = TimeSpan.FromSeconds(1800),
        };

        Assert.True(listener.TryBuildAdvertisements(null, out datagrams));
        Assert.NotEmpty(Assert.Single(datagrams));

        // After a success, a new failure is reported at Error again.
        provider.Failure = new InvalidOperationException("Bad.");
        Assert.False(listener.TryBuildAdvertisements(null, out _));
        Assert.Equal(2, logger.Count(LogLevel.Error));
    }

    /// <summary>Treats absent interface content as normal and produces no error log.</summary>
    [Fact]
    public void TryBuildAdvertisements_WhenTheProviderReturnsNull_ReturnsFalseWithoutLogging()
    {
        SwitchableProvider provider = new();
        ListLogger logger = new();
        Icmpv6RaListener listener = CreateListener(provider, logger);

        Assert.False(listener.TryBuildAdvertisements("eth0", out _));
        Assert.Equal(0, logger.Count(LogLevel.Error));
    }

    /// <summary>
    ///     Allows local-link sources and an unspecified source without a link-layer option, and
    ///     rejects off-link and IPv4 sources.
    /// </summary>
    /// <param name="source">The source address carried by the received datagram.</param>
    /// <param name="withSourceLinkLayerAddress">Whether the solicitation carries a link-layer option.</param>
    /// <param name="expected">Whether the listener admits the solicitation.</param>
    [Theory]
    [InlineData("fe80::1%2", false, true)]
    [InlineData("::", false, true)]
    [InlineData("::", true, false)]
    [InlineData("fe80::1%2", true, true)]
    [InlineData("::1", false, true)]
    [InlineData("2001:db8::1", false, false)]
    [InlineData("::ffff:192.0.2.1", false, false)]
    [InlineData("192.0.2.1", false, false)]
    public void IsAcceptableSolicitation_AcceptsOnlyLocalLinkSources(
        string source,
        bool withSourceLinkLayerAddress,
        bool expected
    )
    {
        RouterSolicitationMessage solicitation = new();

        if (withSourceLinkLayerAddress)
            solicitation.SetSourceLinkLayerAddress([1, 2, 3, 4, 5, 6]);

        Assert.Equal(
            expected,
            Icmpv6RaListener.IsAcceptableSolicitation(IPAddress.Parse(source), solicitation)
        );
    }

    /// <summary>
    ///     Reports the idle protocol state before startup and permits a harmless stop call.
    /// </summary>
    [Fact]
    public async Task IsRunning_IsFalseWhenNotStarted_AndStopAsyncOnAStoppedListenerDoesNothing()
    {
        Icmpv6RaListener listener = CreateListener(new SwitchableProvider(), new ListLogger());

        Assert.False(((IDhcpProtocolService)listener).IsRunning);
        await listener.StopAsync();
    }

    private static Icmpv6RaListener CreateListener(
        IRaAdvertisementProvider provider,
        ILogger<Icmpv6RaListener> logger
    ) => new(provider, Options.Create(new RaProtocolOptions { Enable = true }), logger);

    /// <summary>
    ///     This class is a provider whose result the test changes between calls.
    /// </summary>
    private sealed class SwitchableProvider : IRaAdvertisementProvider
    {
        /// <summary>
        ///     Selects the exception to throw instead of returning advertisement content.
        /// </summary>
        public Exception Failure { get; set; }

        /// <summary>
        ///     Supplies the message for the next successful provider call and can be null to
        ///     suppress that send.
        /// </summary>
        public RouterAdvertisementMessage Message { get; set; }

        /// <summary>
        ///     Returns the configured message or throws the selected exception so the listener's
        ///     next build exercises that outcome.
        /// </summary>
        public RouterAdvertisementMessage BuildCurrentAdvertisement(string interfaceName = null) =>
            Failure is not null ? throw Failure : Message;
    }

    /// <summary>
    ///     This class records the level of every entry it receives.
    /// </summary>
    private sealed class ListLogger : ILogger<Icmpv6RaListener>
    {
        private readonly List<LogLevel> _levels = [];

        /// <summary>Returns a thread-safe count for the requested log level.</summary>
        public int Count(LogLevel level)
        {
            lock (_levels)
                return _levels.Count(l => l == level);
        }

        /// <summary>Returns no scope because the fixture tracks severity alone.</summary>
        public IDisposable BeginScope<TState>(TState state)
            where TState : notnull => null;

        /// <summary>Allows every severity to reach the fixture's recorder.</summary>
        public bool IsEnabled(LogLevel logLevel) => true;

        /// <summary>Records the entry's severity without formatting the text.</summary>
        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception exception,
            Func<TState, Exception, string> formatter
        )
        {
            lock (_levels)
                _levels.Add(logLevel);
        }
    }
}
