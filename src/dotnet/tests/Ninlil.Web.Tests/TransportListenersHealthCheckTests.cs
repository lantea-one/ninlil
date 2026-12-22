using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Ninlil.Dns.Protocol.DnsCrypt;
using Ninlil.Dns.Protocol.DnsOverHttps;
using Ninlil.Dns.Protocol.DnsOverQuic;
using Ninlil.Dns.Protocol.DnsOverTls;
using Ninlil.Dns.Protocol.Plain;
using Ninlil.Dns.Server.DnsCrypt;
using Ninlil.Web.HealthChecks;

// Define our namespace.
namespace Ninlil.Web.Tests;

/// <summary>
///     This class checks that <see cref="TransportListenersHealthCheck" /> follows live option
///     changes and the DNS-over-HTTPS transport gate. The check is constructed directly with no
///     hosted services, so the plain DNS listeners count as not listening in every test; the
///     assertions look only at the transport under test.
/// </summary>
public sealed class TransportListenersHealthCheckTests
{
    /// <summary>
    ///     This class is a minimal <see cref="IOptionsMonitor{TOptions}" /> whose current value
    ///     the test can replace, which stands in for a live settings change.
    /// </summary>
    private sealed class MutableMonitor<T>(T value) : IOptionsMonitor<T>
    {
        /// <inheritdoc />
        public T CurrentValue { get; set; } = value;

        /// <inheritdoc />
        public T Get(string name) => CurrentValue;

        /// <inheritdoc />
        public IDisposable OnChange(Action<T, string> listener) => null;
    }

    /// <summary>
    ///     Enabling DoT after startup makes a missing live listener show up as unhealthy.
    /// </summary>
    [Fact]
    public async Task CheckHealthAsync_AfterDnsOverTlsIsEnabledLive_ReportsItNotListening()
    {
        MutableMonitor<DnsOverTlsOptions> tls = new(new DnsOverTlsOptions { Enable = false });
        TransportListenersHealthCheck check = new(
            [],
            tls,
            new MutableMonitor<DnsOverQuicOptions>(new DnsOverQuicOptions()),
            new MutableMonitor<DnsOverHttpsOptions>(new DnsOverHttpsOptions()),
            new DnsOverHttpsTransportGate(),
            new MutableMonitor<DnsCryptOptions>(new DnsCryptOptions())
        );

        HealthCheckResult before = await check.CheckHealthAsync(new HealthCheckContext());
        Assert.DoesNotContain("DNS-over-TLS", before.Description);

        tls.CurrentValue = new DnsOverTlsOptions { Enable = true };

        HealthCheckResult after = await check.CheckHealthAsync(new HealthCheckContext());
        Assert.Equal(HealthStatus.Unhealthy, after.Status);
        Assert.Contains("DNS-over-TLS", after.Description);
    }

    /// <summary>
    ///     An enabled DoH configuration does not count as listening while its gate is stopped.
    /// </summary>
    [Fact]
    public async Task CheckHealthAsync_WithDnsOverHttpsEnabledAndGateStopped_ReportsItNotListening()
    {
        TransportListenersHealthCheck check = new(
            [],
            new MutableMonitor<DnsOverTlsOptions>(new DnsOverTlsOptions()),
            new MutableMonitor<DnsOverQuicOptions>(new DnsOverQuicOptions()),
            new MutableMonitor<DnsOverHttpsOptions>(new DnsOverHttpsOptions { Enable = true }),
            new DnsOverHttpsTransportGate(),
            new MutableMonitor<DnsCryptOptions>(new DnsCryptOptions())
        );

        HealthCheckResult result = await check.CheckHealthAsync(new HealthCheckContext());

        Assert.Equal(HealthStatus.Unhealthy, result.Status);
        Assert.Contains("DNS-over-HTTPS", result.Description.Split("Listening:")[0]);
    }

    /// <summary>
    ///     Starting the DoH gate moves the configured protocol to the listening group in the
    ///     health description.
    /// </summary>
    [Fact]
    public async Task CheckHealthAsync_WithDnsOverHttpsEnabledAndGateStarted_ReportsItListening()
    {
        DnsOverHttpsTransportGate gate = new();
        await gate.StartAsync(CancellationToken.None);
        TransportListenersHealthCheck check = new(
            [],
            new MutableMonitor<DnsOverTlsOptions>(new DnsOverTlsOptions()),
            new MutableMonitor<DnsOverQuicOptions>(new DnsOverQuicOptions()),
            new MutableMonitor<DnsOverHttpsOptions>(new DnsOverHttpsOptions { Enable = true }),
            gate,
            new MutableMonitor<DnsCryptOptions>(new DnsCryptOptions())
        );

        HealthCheckResult result = await check.CheckHealthAsync(new HealthCheckContext());

        Assert.DoesNotContain("DNS-over-HTTPS", result.Description.Split("Listening:")[0]);
        Assert.Contains("DNS-over-HTTPS", result.Description.Split("Listening:")[1]);
    }

    /// <summary>
    ///     A plain DNS bind failure identifies the attempted address and its diagnostic reason
    ///     without faulting the background task.
    /// </summary>
    [Fact]
    public async Task CheckHealthAsync_WithAPlainListenerThatCouldNotBind_NamesTheAddressAndTheReason()
    {
        // Another socket holds the IPv4 wildcard UDP port, so the listener's bind of "0.0.0.0"
        // fails. The address is listed explicitly because on Windows a listen-everywhere
        // listener falls back to one socket per local address instead of failing. The listener
        // must end without throwing and the check must say why it is not listening.
        using Socket occupant = new(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        occupant.Bind(new IPEndPoint(IPAddress.Any, 0));
        int port = ((IPEndPoint)occupant.LocalEndPoint).Port;

        // The pipeline is never used: the bind fails before the first receive.
        UdpDnsListener udp = new(
            null,
            new MutableMonitor<PlainProtocolOptions>(
                new PlainProtocolOptions { Port = port, ListenAddresses = "0.0.0.0" }
            ),
            NullLogger<UdpDnsListener>.Instance
        );
        await udp.StartAsync(CancellationToken.None);
        await Task.WhenAny(udp.ExecuteTask, Task.Delay(TimeSpan.FromSeconds(5)));
        Assert.False(udp.ExecuteTask.IsFaulted);

        TransportListenersHealthCheck check = new(
            [udp],
            new MutableMonitor<DnsOverTlsOptions>(new DnsOverTlsOptions()),
            new MutableMonitor<DnsOverQuicOptions>(new DnsOverQuicOptions()),
            new MutableMonitor<DnsOverHttpsOptions>(new DnsOverHttpsOptions()),
            new DnsOverHttpsTransportGate(),
            new MutableMonitor<DnsCryptOptions>(new DnsCryptOptions())
        );

        HealthCheckResult result = await check.CheckHealthAsync(new HealthCheckContext());

        Assert.Equal(HealthStatus.Unhealthy, result.Status);
        Assert.True(
            result.Description.Contains("Plain/UDP (0.0.0.0 ("),
            $"Expected the listener name and address, got: {result.Description}"
        );
        Assert.True(
            PortTakenReason.IsIn(result.Description),
            $"Expected an OS port-taken reason ({PortTakenReason.Describe()}), got: {result.Description}"
        );
    }
}
