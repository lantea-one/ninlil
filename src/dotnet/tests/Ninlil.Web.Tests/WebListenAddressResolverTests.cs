using System.Net;
using Microsoft.Extensions.Logging;
using Ninlil.Web.Options;
using Ninlil.Web.Startup;

// Define our namespace.
namespace Ninlil.Web.Tests;

/// <summary>
///     This class tests the rules of <see cref="WebListenAddressResolver" /> for the web listener
///     directly, without a host: bind every address by default, skip an address this host does
///     not have instead of failing startup, and fall back to loopback, never to binding nothing,
///     when no configured address is usable, so the admin console stays reachable from the host
///     itself. Address ownership is faked, so the tests do not depend on the machine's
///     interfaces.
/// </summary>
public class WebListenAddressResolverTests
{
    private static readonly IPAddress Lan = IPAddress.Parse("192.168.1.10");

    /// <summary>
    ///     An empty address setting uses the host's all-interfaces binding representation.
    /// </summary>
    [Fact]
    public void NoAddressesConfigured_BindsEverywhere()
    {
        Assert.Null(Resolve("", _ => true, out _));
    }

    /// <summary>
    ///     An IPv6 wildcard absorbs explicit IPv4 addresses for Kestrel's all-address mode.
    /// </summary>
    [Fact]
    public void TheIPv6Wildcard_BindsEverywhere_SinceKestrelsCoversIPv4Too()
    {
        Assert.Null(Resolve("127.0.0.1, ::", _ => true, out _));
    }

    /// <summary>
    ///     Local addresses accepted by the assignment predicate retain their configured order.
    /// </summary>
    [Fact]
    public void AssignedAddresses_AreBoundAsListed()
    {
        Assert.Equal(
            [Lan, IPAddress.Loopback],
            Resolve("192.168.1.10, 127.0.0.1", _ => true, out _)
        );
    }

    /// <summary>
    ///     A nonlocal address is diagnosed and omitted while another configured address can still
    ///     be used.
    /// </summary>
    [Fact]
    public void AnAddressThisHostDoesNotHave_IsSkippedAndLogged()
    {
        IReadOnlyList<IPAddress> addresses = Resolve(
            "192.168.1.10, 127.0.0.1",
            address => !address.Equals(Lan),
            out ListLogger logger
        );

        Assert.Equal([IPAddress.Loopback], addresses);
        Assert.Contains(logger.Errors, message => message.Contains("192.168.1.10"));
    }

    /// <summary>
    ///     If every configured endpoint is unusable, loopback preserves local administrative
    ///     access.
    /// </summary>
    [Fact]
    public void NoUsableAddress_FallsBackToLoopbackRatherThanLockingTheOperatorOut()
    {
        IReadOnlyList<IPAddress> addresses = Resolve(
            "192.168.1.10, not-an-address",
            address => !address.Equals(Lan),
            out ListLogger logger
        );

        Assert.Equal([IPAddress.Loopback, IPAddress.IPv6Loopback], addresses);
        Assert.Contains(logger.Errors, message => message.Contains("not-an-address"));
        Assert.Contains(logger.Errors, message => message.Contains("loopback only"));
    }

    /// <summary>
    ///     The loopback fallback contains no IPv6 address when IPv6 binding is unavailable.
    /// </summary>
    [Fact]
    public void NoUsableAddress_WithoutIPv6_FallsBackToIPv4LoopbackAlone()
    {
        IReadOnlyList<IPAddress> addresses = Resolve(
            "192.168.1.10",
            address => address.Equals(IPAddress.Loopback),
            out _
        );

        Assert.Equal([IPAddress.Loopback], addresses);
    }

    private static IReadOnlyList<IPAddress> Resolve(
        string listenAddresses,
        Func<IPAddress, bool> isAssigned,
        out ListLogger logger
    )
    {
        logger = new ListLogger();
        return WebListenAddressResolver.Resolve(
            new WebListenOptions { ListenAddresses = listenAddresses },
            logger,
            isAssigned
        );
    }

    /// <summary>This class keeps every error-level message logged to it.</summary>
    private sealed class ListLogger : ILogger
    {
        /// <summary>
        ///     Contains formatted bind-resolution errors for assertions about rejected addresses.
        /// </summary>
        public List<string> Errors { get; } = [];

        /// <summary>
        ///     Ignores log scopes because only the rendered diagnostics are collected.
        /// </summary>
        public IDisposable BeginScope<TState>(TState state)
            where TState : notnull => null;

        /// <summary>
        ///     Lets the resolver emit diagnostic entries at any level.
        /// </summary>
        public bool IsEnabled(LogLevel logLevel) => true;

        /// <summary>
        ///     Captures error messages from the resolver for comparison in the assertions.
        /// </summary>
        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception exception,
            Func<TState, Exception, string> formatter
        )
        {
            if (logLevel >= LogLevel.Error)
                Errors.Add(formatter(state, exception));
        }
    }
}
