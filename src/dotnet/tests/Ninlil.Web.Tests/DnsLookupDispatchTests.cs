using System.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Exceptions;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Server.Core.Forwarding;
using Ninlil.Dns.Server.Forwarding;
using Ninlil.Dns.Server.Forwarding.Definition;
using Ninlil.Web.Controllers;
using Ninlil.Web.Models;

// Define our namespace.
namespace Ninlil.Web.Tests;

/// <summary>
///     Exercises diagnostic dispatch with the real definition parser and a recording endpoint.
///     Resolution and transport failures require no network or system DNS configuration.
/// </summary>
[Collection(WebTestCollection.Name)]
public sealed class DnsLookupDispatchTests
{
    /// <summary>One resolution supplies the address while the encrypted transport keeps the host name.</summary>
    [Theory]
    [InlineData(DnsLookupTransport.Tls, "resolver.example.test", 853)]
    [InlineData(DnsLookupTransport.Quic, "quic://resolver.example.test:8853", 8853)]
    [InlineData(DnsLookupTransport.Https, "https://resolver.example.test/dns-query", 443)]
    [InlineData(DnsLookupTransport.Https, "https://resolver.example.test/", 443)]
    [InlineData(DnsLookupTransport.Tcp, "resolver.example.test:5353", 5353)]
    [InlineData(DnsLookupTransport.Udp, "resolver.example.test", 53)]
    public async Task Lookup_HostName_ResolvesOnceAndPreservesTheOriginalName(
        DnsLookupTransport transport,
        string server,
        int port
    )
    {
        Endpoint endpoint = new();
        var response = await Controller(endpoint)
            .Lookup(
                new("münchen.example.", DnsResourceRecordTypeEnum.Aaaa, server, transport),
                CancellationToken.None
            );
        var result = Assert.IsType<DnsLookupResult>(
            Assert.IsType<OkObjectResult>(response.Result).Value
        );
        Assert.Equal("resolver.example.test", Assert.Single(endpoint.Hosts));
        Assert.Equal(
            "resolver.example.test",
            endpoint.Definition.DohUri?.Host ?? endpoint.Definition.TlsHostName
        );
        Assert.Equal("192.0.2.10", result.ServerAddress);
        Assert.Equal(port, result.Port);
        Assert.Equal(transport == DnsLookupTransport.Tcp, endpoint.TcpOnly);
        Assert.Equal("xn--mnchen-3ya.example.", result.Name);
        Assert.Equal("RCODE4000", result.ResponseCode);
        Assert.Equal("TYPE65400", Assert.Single(result.Answers).Type);
        Assert.Equal(@"\# 2 ABCD", result.Answers[0].Data);
    }

    /// <summary>IP literals avoid a bootstrap query even for a custom port.</summary>
    [Fact]
    public async Task Lookup_BracketedIpv6WithPort_UsesTheLiteralAndQueriesTheRoot()
    {
        Endpoint endpoint = new();
        var response = await Controller(endpoint)
            .Lookup(
                new(
                    ".",
                    DnsResourceRecordTypeEnum.NS,
                    "[2001:db8::53]:9053",
                    DnsLookupTransport.Tcp
                ),
                CancellationToken.None
            );
        var result = Assert.IsType<DnsLookupResult>(
            Assert.IsType<OkObjectResult>(response.Result).Value
        );
        Assert.Equal(".", result.Name);
        Assert.Equal("2001:db8::53", result.ServerAddress);
        Assert.Equal(9053, result.Port);
        Assert.Empty(endpoint.Hosts);
    }

    /// <summary>Malformed endpoint choices fail before bootstrap resolution or dispatch.</summary>
    [Theory]
    [InlineData(DnsLookupTransport.Tcp, "udp://example.test")]
    [InlineData(DnsLookupTransport.Tls, "resolver.example.test:0")]
    [InlineData(DnsLookupTransport.Udp, "0.0.0.0")]
    [InlineData(DnsLookupTransport.Udp, "224.0.0.1")]
    [InlineData(DnsLookupTransport.Tcp, "[::ffff:224.0.0.1]:53")]
    [InlineData(DnsLookupTransport.Https, "https://user:password@example.test/dns-query")]
    [InlineData(DnsLookupTransport.Https, "https://example.test/dns-query?key=value")]
    [InlineData(DnsLookupTransport.Https, "https://example.test/dns-query#fragment")]
    [InlineData(DnsLookupTransport.DnsCrypt, "sdns://invalid")]
    public async Task Lookup_InvalidServer_RejectsBeforeNetworkAccess(
        DnsLookupTransport transport,
        string server
    )
    {
        Endpoint endpoint = new();
        await Assert.ThrowsAsync<ValidationException>(() =>
            Controller(endpoint)
                .Lookup(
                    new("example.test", DnsResourceRecordTypeEnum.A, server, transport),
                    CancellationToken.None
                )
        );
        Assert.Empty(endpoint.Hosts);
        Assert.Null(endpoint.Definition);
    }

    /// <summary>Operator errors distinguish a failed exchange from a timeout without forwarding diagnostics.</summary>
    [Theory]
    [InlineData(true, 504)]
    [InlineData(false, 502)]
    public async Task Lookup_TransportFailure_HidesUnderlyingDetails(bool timeout, int status)
    {
        Endpoint endpoint = new()
        {
            Failure = timeout
                ? new TimeoutException("sensitive")
                : new InvalidDataException("sensitive"),
        };
        var response = await Controller(endpoint)
            .Lookup(
                new(
                    "example.test",
                    DnsResourceRecordTypeEnum.A,
                    "192.0.2.10",
                    DnsLookupTransport.Udp
                ),
                CancellationToken.None
            );
        var problem = Assert.IsType<ProblemDetails>(
            Assert.IsType<ObjectResult>(response.Result).Value
        );
        Assert.Equal(status, problem.Status);
        Assert.DoesNotContain("sensitive", problem.Detail);
    }

    /// <summary>A caller disconnect cancels an outstanding query instead of reporting a DNS timeout.</summary>
    [Fact]
    public async Task Lookup_CallerCancels_PropagatesCancellation()
    {
        using CancellationTokenSource source = new();
        Endpoint endpoint = new() { Cancel = source.Cancel };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Controller(endpoint)
                .Lookup(
                    new(
                        "_ldap._tcp.example.test.",
                        DnsResourceRecordTypeEnum.Srv,
                        "192.0.2.10",
                        DnsLookupTransport.Tcp
                    ),
                    source.Token
                )
        );
    }

    private static DnsLookupController Controller(Endpoint endpoint) =>
        new(new UpstreamForwarderDefinitionParser(), endpoint, endpoint)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
        };

    /// <summary>Records the endpoint and simulates an unfamiliar reply or a transport failure.</summary>
    private sealed class Endpoint : IForwarderHostResolver, IDnsLookupClient
    {
        /// <summary>Names supplied for resolution in call order.</summary>
        public List<string> Hosts { get; } = [];

        /// <summary>Resolved endpoint passed to the transport.</summary>
        public UpstreamForwarderDefinition Definition { get; private set; }

        /// <summary>Whether the caller selects direct TCP.</summary>
        public bool TcpOnly { get; private set; }

        /// <summary>Optional simulated network failure.</summary>
        public Exception Failure { get; init; }

        /// <summary>Interrupts the test request during transport dispatch.</summary>
        public Action Cancel { get; init; }

        /// <inheritdoc/>
        public Task<IPAddress[]> ResolveAsync(string host, CancellationToken stoppingToken)
        {
            Hosts.Add(host);
            return Task.FromResult(new[] { IPAddress.Parse("192.0.2.10") });
        }

        /// <inheritdoc/>
        public Task<DnsMessage> QueryAsync(
            UpstreamForwarderDefinition definition,
            DnsMessage query,
            bool tcpOnly,
            CancellationToken stoppingToken
        )
        {
            Definition = definition;
            TcpOnly = tcpOnly;
            Cancel?.Invoke();
            stoppingToken.ThrowIfCancellationRequested();
            if (Failure is not null)
                throw Failure;
            return Task.FromResult(
                new DnsMessage
                {
                    IsResponse = true,
                    ResponseCode = (DnsResponseCodeEnum)4000,
                    Answers =
                    [
                        new(
                            query.Questions.Single().Name,
                            (DnsResourceRecordTypeEnum)65400,
                            DnsClassEnum.Internet,
                            30,
                            [0xab, 0xcd]
                        ),
                    ],
                }
            );
        }
    }
}
