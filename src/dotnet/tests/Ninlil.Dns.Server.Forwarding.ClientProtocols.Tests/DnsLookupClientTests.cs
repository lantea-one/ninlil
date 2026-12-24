using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Server.Core.Forwarding;
using Ninlil.Dns.Server.Forwarding.Clients;

// Define our namespace.
namespace Ninlil.Dns.Server.Forwarding.ClientProtocols.Tests;

/// <summary>
///     Exercises a TCP-only resolver on loopback and the HTTP representation and socket
///     policy for a single diagnostic lookup. Fake HTTP bodies never leave the process.
/// </summary>
public sealed class DnsLookupClientTests
{
    private static DnsMessage Question() =>
        new()
        {
            Id = 41,
            RecursionDesired = true,
            Questions =
            {
                new DnsQuestion(
                    DnsName.Parse("lookup.example."),
                    DnsResourceRecordTypeEnum.A,
                    DnsClassEnum.Internet
                ),
            },
        };

    /// <summary>A TCP-only resolver receives a framed query and can return a negative DNS answer.</summary>
    [Fact]
    public async Task QueryAsync_TcpOnly_ReturnsTheResponseAndRestoresTheCallerId()
    {
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(10));
        using TcpListener listener = new(IPAddress.Loopback, 0);
        listener.Start();
        IPEndPoint endpoint = (IPEndPoint)listener.LocalEndpoint;
        DnsMessage query = Question();
        var definition = new UpstreamForwarderDefinition(
            UpstreamForwarderProtocolEnum.Plain,
            endpoint.ToString(),
            endpoint.Address,
            endpoint.Port
        );
        DnsLookupClient client = new([
            new StubForwarder(query, UpstreamForwarderProtocolEnum.Plain),
        ]);
        Task<DnsMessage> exchange = client.QueryAsync(definition, query, true, deadline.Token);
        Task<TcpClient> accept = listener.AcceptTcpClientAsync(deadline.Token).AsTask();
        // The stub completes immediately if the lookup incorrectly chooses its UDP-first path.
        Assert.Same(accept, await Task.WhenAny(accept, exchange));
        using TcpClient tcp = await accept;
        using NetworkStream stream = tcp.GetStream();
        byte[] size = new byte[2];
        await stream.ReadExactlyAsync(size, deadline.Token);
        byte[] data = new byte[BinaryPrimitives.ReadUInt16BigEndian(size)];
        await stream.ReadExactlyAsync(data, deadline.Token);
        DnsMessage sent = DnsMessageReader.Read(data);
        Assert.Equal(query.Questions, sent.Questions);
        sent.IsResponse = true;
        sent.ResponseCode = DnsResponseCodeEnum.NxDomain;
        data = DnsMessageWriter.Write(sent);
        BinaryPrimitives.WriteUInt16BigEndian(size, (ushort)data.Length);
        await stream.WriteAsync(size, deadline.Token);
        await stream.WriteAsync(data, deadline.Token);
        DnsMessage reply = await exchange;
        Assert.Equal(query.Id, reply.Id);
        Assert.Equal(DnsResponseCodeEnum.NxDomain, reply.ResponseCode);
    }

    /// <summary>Transport correlation also requires a standard response to the submitted question.</summary>
    [Theory]
    [InlineData("query")]
    [InlineData("opcode")]
    [InlineData("question")]
    public async Task QueryAsync_InvalidReply_RefusesTheExchange(string mismatch)
    {
        DnsMessage reply = Question();
        reply.IsResponse = mismatch != "query";
        if (mismatch == "opcode")
            reply.Opcode = DnsOpcodeEnum.Update;
        if (mismatch == "question")
            reply.Questions.Clear();
        var definition = new UpstreamForwarderDefinition(
            UpstreamForwarderProtocolEnum.Tls,
            "localhost",
            IPAddress.Loopback,
            853
        );
        DnsLookupClient client = new([new StubForwarder(reply)]);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            client.QueryAsync(definition, Question(), false, CancellationToken.None)
        );
    }

    /// <summary>Content with the wrong media type is refused even when its bytes form a DNS response.</summary>
    [Fact]
    public async Task ExchangeAsync_UnexpectedMediaType_RefusesTheBody()
    {
        DnsMessage reply = Question();
        reply.IsResponse = true;
        using HttpClient http = new(
            new ReplyHandler(() => new ByteArrayContent(DnsMessageWriter.Write(reply)))
        );
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            HttpsForwarderClient.ExchangeAsync(
                http,
                new Uri("https://resolver.invalid/dns-query"),
                Question(),
                true,
                CancellationToken.None
            )
        );
    }

    /// <summary>A streamed body with no declared length stops at the DNS media size limit.</summary>
    [Fact]
    public async Task ExchangeAsync_OversizedChunkedMessage_StopsReadingAtTheWireLimit()
    {
        ChunkedContent body = new();
        using HttpClient http = new(new ReplyHandler(() => body));
        await Assert.ThrowsAsync<HttpRequestException>(() =>
            HttpsForwarderClient.ExchangeAsync(
                http,
                new Uri("https://resolver.invalid/dns-query"),
                Question(),
                true,
                CancellationToken.None
            )
        );
        Assert.InRange(body.Offered, 1, 65536);
    }

    /// <summary>The HTTP handler connects to the pinned address and keeps hostname validation enabled.</summary>
    [Fact]
    public async Task CreateHttpsHandler_ResolvedTarget_ConnectsOnlyToTheSelectedEndpoint()
    {
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(10));
        using TcpListener listener = new(IPAddress.Loopback, 0);
        listener.Start();
        IPEndPoint endpoint = (IPEndPoint)listener.LocalEndpoint;
        Uri uri = new($"https://resolver.invalid:{endpoint.Port}/dns-query");
        var definition = new UpstreamForwarderDefinition(
            UpstreamForwarderProtocolEnum.Https,
            uri.AbsoluteUri,
            endpoint.Address,
            endpoint.Port,
            DohUri: uri
        );
        using SocketsHttpHandler handler = DnsLookupClient.CreateHttpsHandler(definition);
        Assert.False(handler.AllowAutoRedirect);
        Assert.False(handler.UseProxy);
        Assert.False(handler.UseCookies);
        Assert.Null(handler.Credentials);
        Assert.Null(handler.SslOptions.RemoteCertificateValidationCallback);
        await using Stream stream = await handler.ConnectCallback(null, deadline.Token);
        using TcpClient peer = await listener.AcceptTcpClientAsync(deadline.Token);
        await stream.WriteAsync(new byte[] { 123 }, deadline.Token);
        byte[] data = new byte[1];
        await peer.GetStream().ReadExactlyAsync(data, deadline.Token);
        Assert.Equal(123, data[0]);
    }

    /// <summary>Returns a predetermined reply through the normal transport dispatch interface.</summary>
    private sealed class StubForwarder(
        DnsMessage reply,
        UpstreamForwarderProtocolEnum protocol = UpstreamForwarderProtocolEnum.Tls
    ) : IUpstreamForwarderClient
    {
        /// <inheritdoc />
        public UpstreamForwarderProtocolEnum Protocol => protocol;

        /// <inheritdoc />
        public Task<DnsMessage> ForwardAsync(
            UpstreamForwarderDefinition definition,
            DnsMessage query,
            CancellationToken stoppingToken = default
        ) => Task.FromResult(reply);
    }

    /// <summary>Supplies a single synthetic response body to the HTTP exchange.</summary>
    private sealed class ReplyHandler(Func<HttpContent> content) : HttpMessageHandler
    {
        /// <inheritdoc />
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken stoppingToken
        ) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content() });
    }

    /// <summary>Counts bytes offered to the buffering stream by a reply with an unknown size.</summary>
    private sealed class ChunkedContent : HttpContent
    {
        /// <summary>Bytes offered, including the write that exceeds the buffer.</summary>
        public int Offered { get; private set; }

        /// <summary>Describes a DNS representation with an undeclared length.</summary>
        public ChunkedContent() =>
            Headers.ContentType = new MediaTypeHeaderValue("application/dns-message");

        /// <inheritdoc />
        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }

        /// <inheritdoc />
        protected override async Task SerializeToStreamAsync(
            Stream stream,
            TransportContext context
        )
        {
            byte[] bytes = new byte[1024];
            for (int i = 0; i < 128; i++)
            {
                Offered += bytes.Length;
                await stream.WriteAsync(bytes);
            }
        }
    }
}
