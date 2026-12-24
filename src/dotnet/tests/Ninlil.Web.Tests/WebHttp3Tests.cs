using System.Net;
using System.Net.Http.Headers;
using System.Net.Quic;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Protocol.DnsOverHttps;
using Ninlil.Dns.Server.Core.Certificates;
using Ninlil.Dns.Server.Core.Transport;
using Ninlil.Web.Options;

// Define our namespace.
namespace Ninlil.Web.Tests;

/// <summary>
///     Uses a second host with real Kestrel sockets to verify HTTPS negotiation and the
///     DNS wire response. TestServer cannot exercise ALPN, Alt-Svc or the UDP listener.
/// </summary>
[Collection(WebTestCollection.Name)]
public sealed class WebHttp3Tests(NinlilDnsWebApplicationFactory factory)
{
    /// <summary>Checks exact HTTP/3 and the TCP protocols on the same HTTPS port.</summary>
    [Fact]
    public async Task DnsOverHttps_Http3Enabled_AnswersOverQuicAndAdvertisesTheHttpsPort()
    {
        if (QuicRuntime.IsBlocked || !QuicListener.IsSupported || !QuicConnection.IsSupported)
            return;

        await using WebApplicationFactory<Program> host = Start(enabled: true);
        using HttpClient client = CreateClient(host);
        await QueryAsync(client, HttpVersion.Version30);
        foreach (Version version in new[] { HttpVersion.Version11, HttpVersion.Version20 })
        {
            string advertisement = await QueryAsync(client, version);
            Assert.Contains($"h3=\":{client.BaseAddress.Port}\"", advertisement);
        }

        // The DoH switch can still close the route without stopping the web listener.
        await host
            .Services.GetRequiredService<DnsOverHttpsTransportGate>()
            .StopAsync(CancellationToken.None);
        using HttpRequestMessage disabled = new(HttpMethod.Get, "/dns-query")
        {
            Version = HttpVersion.Version30,
            VersionPolicy = HttpVersionPolicy.RequestVersionExact,
        };
        using HttpResponseMessage response = await client.SendAsync(disabled);
        Assert.Equal(HttpVersion.Version30, response.Version);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    /// <summary>A TCP-only listener must not advertise a QUIC endpoint to clients.</summary>
    [Theory]
    [InlineData(false, "None")]
    [InlineData(true, "Tls12")]
    public async Task DnsOverHttps_Http3DisabledOrTls13Excluded_ServesHttp2WithoutAltSvc(
        bool enabled,
        string protocols
    )
    {
        await using WebApplicationFactory<Program> host = Start(enabled, protocols);
        using HttpClient client = CreateClient(host);
        Assert.Empty(await QueryAsync(client, HttpVersion.Version20));
    }

    private WebApplicationFactory<Program> Start(bool enabled, string protocols = "None")
    {
        Dictionary<string, string> overrides = new()
        {
            ["NINLIL_DNS_SERVER_WEB_ENABLE_HTTP3"] = enabled.ToString(),
            ["NINLIL_DNS_SERVER_WEB_CERTIFICATE_ALLOWED_PROTOCOLS"] = protocols,
            ["NINLIL_DNS_SERVER_PROTOCOL_DNS_OVER_HTTPS_ENABLE"] = "true",
            ["NINLIL_DNS_SERVER_PROTOCOL_DNS_OVER_HTTPS_PATH"] = "/dns-query",
        };
        Dictionary<string, string> previous = overrides.Keys.ToDictionary(
            key => key,
            Environment.GetEnvironmentVariable
        );
        try
        {
            foreach ((string key, string value) in overrides)
                Environment.SetEnvironmentVariable(key, value);
            return factory.CreateSecondHost(_ => { }, useKestrel: true);
        }
        finally
        {
            foreach ((string key, string value) in previous)
                Environment.SetEnvironmentVariable(key, value);
        }
    }

    private static HttpClient CreateClient(WebApplicationFactory<Program> host)
    {
        int port = host.Services.GetRequiredService<WebListenOptions>().HttpsPort;
        // Pin the actual self-signed certificate of this test host.
        byte[] expected = host
            .Services.GetRequiredService<ReloadableTlsCertificateProvider>()
            .Current.RawData;
        SocketsHttpHandler handler = new() { UseProxy = false };
        handler.SslOptions.RemoteCertificateValidationCallback = (_, cert, _, _) =>
            cert is not null && expected.AsSpan().SequenceEqual(cert.GetRawCertData());
        return new HttpClient(handler)
        {
            BaseAddress = new Uri($"https://127.0.0.1:{port}"),
            Timeout = TimeSpan.FromSeconds(12),
        };
    }

    private static async Task<string> QueryAsync(HttpClient client, Version version)
    {
        DnsMessage query = new()
        {
            Id = 321,
            Questions =
            {
                new DnsQuestion(
                    DnsName.Parse("http3.invalid."),
                    DnsResourceRecordTypeEnum.A,
                    DnsClassEnum.Internet
                ),
            },
        };
        using HttpRequestMessage request = new(HttpMethod.Post, "/dns-query")
        {
            Version = version,
            VersionPolicy = HttpVersionPolicy.RequestVersionExact,
            Content = new ByteArrayContent(DnsMessageWriter.Write(query)),
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/dns-message");
        using HttpResponseMessage response = await client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        Assert.Equal(version, response.Version);
        Assert.Equal("application/dns-message", response.Content.Headers.ContentType.MediaType);
        DnsMessage answer = DnsMessageReader.Read(await response.Content.ReadAsByteArrayAsync());
        Assert.True(answer.IsResponse);
        Assert.Equal(query.Id, answer.Id);
        Assert.Equal(query.Questions[0].Name, Assert.Single(answer.Questions).Name);
        return response.Headers.TryGetValues("Alt-Svc", out IEnumerable<string> values)
            ? string.Join(",", values)
            : "";
    }
}
