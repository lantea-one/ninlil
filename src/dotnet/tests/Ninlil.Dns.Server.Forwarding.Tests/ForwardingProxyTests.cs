using System.Buffers.Binary;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.Versioning;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Server.Core.Forwarding;
using Ninlil.Dns.Server.Forwarding.Extension;

// Define our namespace.
namespace Ninlil.Dns.Server.Forwarding.Tests;

/// <summary>Exercises the configured forwarding clients against loopback proxies and detects direct connections.</summary>
[SupportedOSPlatform("linux")]
[SupportedOSPlatform("macos")]
[SupportedOSPlatform("windows")]
public sealed class ForwardingProxyTests
{
    /// <summary>Invalid proxy settings stop startup without echoing a potentially sensitive URL.</summary>
    [Theory]
    [InlineData(" ")]
    [InlineData("socks4://proxy.test:1080")]
    [InlineData("https://proxy.test:3128")]
    [InlineData("socks5://proxy.test")]
    [InlineData("http://proxy.test")]
    [InlineData("http://proxy.test:0")]
    [InlineData("socks5://proxy.test:65536")]
    [InlineData("http://user:password@proxy.test:3128")]
    [InlineData("http://@proxy.test:3128")]
    [InlineData("http://proxy.test:3128/../")]
    [InlineData("http://proxy.test:3128/?x=1")]
    [InlineData("socks5://proxy.test:1080#fragment")]
    public void AddForwarding_InvalidProxyUrl_RejectsTheSetting(string url)
    {
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() =>
            Services(url)
        );
        Assert.Contains("ProxyUrl", error.Message);
        Assert.DoesNotContain("password", error.Message);
    }

    /// <summary>The proxy limits configured transports while the operator's lookup stays direct.</summary>
    [Theory]
    [InlineData("http://proxy.test:80", 1)]
    [InlineData("socks5://[2001:db8::1]:1080/", 3)]
    public async Task QueryAsync_ProxyEnabled_DiagnosticUdpStillContactsTheSelectedServer(
        string proxy,
        int expectedClients
    )
    {
        using ServiceProvider services = Services(proxy);
        Assert.Equal(expectedClients, services.GetServices<IUpstreamForwarderClient>().Count());
        using UdpClient target = new(new IPEndPoint(IPAddress.Loopback, 0));
        IPEndPoint endpoint = (IPEndPoint)target.Client.LocalEndPoint;
        UpstreamForwarderDefinition definition = services
            .GetRequiredService<IUpstreamForwarderDefinitionParser>()
            .Parse($"udp://{endpoint}");
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(5));
        Task<DnsMessage> request = services
            .GetRequiredService<IDnsLookupClient>()
            .QueryAsync(definition, Question(), false, timeout.Token);
        UdpReceiveResult received = await target.ReceiveAsync(timeout.Token);
        DnsMessage reply = DnsMessageReader.Read(received.Buffer);
        reply.IsResponse = true;
        await target.SendAsync(
            DnsMessageWriter.Write(reply),
            received.RemoteEndPoint,
            timeout.Token
        );
        Assert.Equal(17, (await request).Id);
    }

    /// <summary>The proxy receives CONNECT for the DoT destination before TLS authenticates the upstream name.</summary>
    [Fact]
    public async Task ForwardAsync_TlsThroughSocks5_ConnectsThroughProxyWithUpstreamServerName()
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
        using TcpListener proxy = Listen();
        using TcpListener target = Listen();
        using ServiceProvider services = Services(proxy, "socks5");
        UpstreamForwarderDefinition definition = new(
            UpstreamForwarderProtocolEnum.Tls,
            $"tls://upstream.test:{Port(target)}",
            IPAddress.Loopback,
            Port(target),
            "upstream.test"
        );
        Task<TcpClient> viaProxy = proxy.AcceptTcpClientAsync(timeout.Token).AsTask();
        Task<TcpClient> direct = target.AcceptTcpClientAsync(timeout.Token).AsTask();
        Task<DnsMessage> exchange = Client(services, definition)
            .ForwardAsync(definition, Question(), timeout.Token);
        Task first = await Task.WhenAny(viaProxy, direct, exchange);
        try
        {
            Assert.True(
                first == viaProxy,
                "The configured SOCKS5 proxy must receive the DoT connection."
            );
            using TcpClient peer = await viaProxy;
            NetworkStream stream = peer.GetStream();
            await AcceptTunnel(stream, Port(target), timeout.Token);
            using SslStream tls = new(stream);
            string serverName = null;
            await Assert.ThrowsAnyAsync<Exception>(async () =>
                await tls.AuthenticateAsServerAsync(
                    (_, hello, _, _) =>
                    {
                        serverName = hello.ServerName;
                        throw new IOException("The fixture stops after observing the ClientHello.");
                    },
                    null,
                    timeout.Token
                )
            );
            Assert.Equal("upstream.test", serverName);
        }
        finally
        {
            await timeout.CancelAsync();
            if (direct.IsCompletedSuccessfully)
                (await direct).Dispose();
            await Record.ExceptionAsync(async () => await exchange);
        }
    }

    /// <summary>A framed DNS query and its answer traverse SOCKS5 even when the target has no DNS listener.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ForwardAsync_ExplicitTcpThroughSocks5_ExchangesDnsFrames(
        bool proxyResolvesHost
    )
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(8));
        using TcpListener proxy = Listen();
        using TcpListener target = Listen();
        using ServiceProvider services = Services(proxy, "socks5");
        UpstreamForwarderDefinition definition = proxyResolvesHost
            ? new(
                UpstreamForwarderProtocolEnum.Plain,
                $"tcp://upstream.invalid:{Port(target)}",
                null,
                Port(target),
                TlsHostName: "upstream.invalid"
            )
            : TcpDefinition(target);
        Task<DnsMessage> query = Client(services, definition)
            .ForwardAsync(definition, Question(), timeout.Token);
        using TcpClient peer = await proxy.AcceptTcpClientAsync(timeout.Token);
        NetworkStream stream = peer.GetStream();
        await AcceptTunnel(
            stream,
            Port(target),
            timeout.Token,
            proxyResolvesHost ? "upstream.invalid" : null
        );
        byte[] length = await Read(stream, 2, timeout.Token);
        byte[] message = await Read(
            stream,
            BinaryPrimitives.ReadUInt16BigEndian(length),
            timeout.Token
        );
        DnsMessage response = DnsMessageReader.Read(message);
        Assert.Equal(DnsName.Parse("question.test."), response.Questions.Single().Name);
        response.IsResponse = true;
        byte[] answer = DnsMessageWriter.Write(response);
        BinaryPrimitives.WriteUInt16BigEndian(length, (ushort)answer.Length);
        await stream.WriteAsync(length, timeout.Token);
        await stream.WriteAsync(answer, timeout.Token);
        Assert.Equal(17, (await query).Id);
        Assert.False(target.Pending());
    }

    /// <summary>Both proxy schemes carry the HTTPS tunnel to the requested DNS endpoint.</summary>
    [Theory]
    [InlineData("http")]
    [InlineData("socks5")]
    public async Task ForwardAsync_HttpsThroughProxy_SendsConnectForDnsEndpoint(string scheme)
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(8));
        using TcpListener proxy = Listen();
        using TcpListener target = Listen();
        Uri uri = new($"https://127.0.0.1:{Port(target)}/dns-query");
        UpstreamForwarderDefinition definition = new(
            UpstreamForwarderProtocolEnum.Https,
            uri.ToString(),
            null,
            uri.Port,
            DohUri: uri
        );
        using ServiceProvider services = Services(proxy, scheme);
        Task<DnsMessage> query = Client(services, definition)
            .ForwardAsync(definition, Question(), timeout.Token);
        using (TcpClient peer = await proxy.AcceptTcpClientAsync(timeout.Token))
        {
            NetworkStream stream = peer.GetStream();
            if (scheme == "http")
            {
                using StreamReader reader = new(stream, leaveOpen: true);
                Assert.Equal(
                    $"CONNECT {uri.Authority} HTTP/1.1",
                    await reader.ReadLineAsync(timeout.Token)
                );
                while (await reader.ReadLineAsync(timeout.Token) is { Length: > 0 }) { }
                await stream.WriteAsync(
                    "HTTP/1.1 200 Connection Established\r\n\r\n"u8.ToArray(),
                    timeout.Token
                );
            }
            else
                await AcceptTunnel(stream, uri.Port, timeout.Token);
            // The first TLS record is the handshake inside the established tunnel.
            Assert.Equal(22, (await Read(stream, 1, timeout.Token))[0]);
        }
        Assert.NotNull(await Record.ExceptionAsync(async () => await query));
        Assert.False(target.Pending());
    }

    /// <summary>A rejected negotiation or a cancellation at the proxy never connects directly to the destination.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ForwardAsync_UnavailableSocksTunnel_StopsAtProxy(bool cancel)
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(8));
        using TcpListener proxy = Listen();
        using TcpListener target = Listen();
        using ServiceProvider services = Services(proxy, "socks5");
        UpstreamForwarderDefinition definition = TcpDefinition(target);
        Task<DnsMessage> query = Client(services, definition)
            .ForwardAsync(definition, Question(), timeout.Token);
        using TcpClient peer = await proxy.AcceptTcpClientAsync(timeout.Token);
        NetworkStream stream = peer.GetStream();
        Assert.Equal(5, (await Read(stream, 1, timeout.Token))[0]);
        if (cancel)
        {
            await timeout.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await query);
        }
        else
        {
            await stream.WriteAsync(new byte[] { 4, 0 }, timeout.Token);
            Assert.NotNull(
                await Record.ExceptionAsync(async () => await query.WaitAsync(timeout.Token))
            );
            Assert.False(timeout.IsCancellationRequested);
        }
        Assert.False(target.Pending());
    }

    private static UpstreamForwarderDefinition TcpDefinition(TcpListener target) =>
        new(
            UpstreamForwarderProtocolEnum.Plain,
            $"tcp://127.0.0.1:{Port(target)}",
            IPAddress.Loopback,
            Port(target)
        );

    private static ServiceProvider Services(TcpListener proxy, string scheme) =>
        Services($"{scheme}://127.0.0.1:{Port(proxy)}");

    private static ServiceProvider Services(string url)
    {
        IConfiguration config = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string> { ["DnsServer:Forwarding:ProxyUrl"] = url }
            )
            .Build();
        return new ServiceCollection()
            .AddLogging()
            .AddNinlilDnsServerForwarding(config)
            .BuildServiceProvider();
    }

    private static IUpstreamForwarderClient Client(
        ServiceProvider services,
        UpstreamForwarderDefinition definition
    ) =>
        services
            .GetServices<IUpstreamForwarderClient>()
            .Single(client => client.Protocol == definition.Protocol);

    private static DnsMessage Question() =>
        new()
        {
            Id = 17,
            Questions =
            {
                new DnsQuestion(
                    DnsName.Parse("question.test."),
                    DnsResourceRecordTypeEnum.A,
                    DnsClassEnum.Internet
                ),
            },
        };

    private static TcpListener Listen()
    {
        TcpListener listener = new(IPAddress.Loopback, 0);
        listener.Start();
        return listener;
    }

    private static int Port(TcpListener listener) => ((IPEndPoint)listener.LocalEndpoint).Port;

    // RFC 1928 §§3–6 specify method negotiation and the CONNECT request and reply.
    private static async Task AcceptTunnel(
        NetworkStream stream,
        int port,
        CancellationToken stoppingToken,
        string expectedHost = null
    )
    {
        byte[] greeting = await Read(stream, 2, stoppingToken);
        Assert.Equal(5, greeting[0]);
        Assert.Contains((byte)0, await Read(stream, greeting[1], stoppingToken));
        await stream.WriteAsync(new byte[] { 5, 0 }, stoppingToken);
        byte[] command = await Read(stream, 4, stoppingToken);
        Assert.Equal(new byte[] { 5, 1, 0 }, command[..3]);
        if (expectedHost is null && command[3] == 1)
            Assert.Equal(
                IPAddress.Loopback.GetAddressBytes(),
                await Read(stream, 4, stoppingToken)
            );
        else
        {
            Assert.Equal(3, command[3]);
            int length = (await Read(stream, 1, stoppingToken))[0];
            string host = System.Text.Encoding.ASCII.GetString(
                await Read(stream, length, stoppingToken)
            );
            Assert.Equal(expectedHost ?? "127.0.0.1", host);
        }
        byte[] encodedPort = await Read(stream, 2, stoppingToken);
        Assert.Equal(port, BinaryPrimitives.ReadUInt16BigEndian(encodedPort));
        await stream.WriteAsync(new byte[] { 5, 0, 0, 1, 127, 0, 0, 1, 0, 0 }, stoppingToken);
    }

    private static async Task<byte[]> Read(
        Stream stream,
        int length,
        CancellationToken stoppingToken
    )
    {
        byte[] buffer = new byte[length];
        await stream.ReadExactlyAsync(buffer, stoppingToken);
        return buffer;
    }
}
