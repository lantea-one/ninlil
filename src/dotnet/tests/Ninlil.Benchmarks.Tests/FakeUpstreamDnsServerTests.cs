using System.Net;
using System.Net.Sockets;
using Ninlil.Benchmarks.Pipeline;
using Ninlil.Benchmarks.Tests.Fakes;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;

// Define our namespace.
namespace Ninlil.Benchmarks.Tests;

/// <summary>
///     Queries the benchmark upstream over UDP to check its wire replies and receive count.
/// </summary>
public sealed class FakeUpstreamDnsServerTests
{
    /// <summary>Queries for other types return NODATA while echoing the question.</summary>
    [Theory]
    [InlineData(DnsResourceRecordTypeEnum.Aaaa)]
    [InlineData(DnsResourceRecordTypeEnum.DS)]
    [InlineData(DnsResourceRecordTypeEnum.DnsKey)]
    public async Task Receive_NonAQuery_ReturnsNoData(DnsResourceRecordTypeEnum type)
    {
        await using FakeUpstreamDnsServer upstream = new();
        DnsQuestion question = new(DnsName.Parse("miss.bench.test"), type, DnsClassEnum.Internet);

        DnsMessage response = await QueryAsync(
            new IPEndPoint(IPAddress.Loopback, upstream.Port),
            question
        );

        Assert.Equal(DnsResponseCodeEnum.NoError, response.ResponseCode);
        Assert.Equal(question, Assert.Single(response.Questions));
        Assert.Empty(response.Answers);
        Assert.Equal(1, upstream.ReceivedCount);
    }

    /// <summary>A queries get the fixed benchmark address and count once per datagram.</summary>
    [Fact]
    public async Task Receive_TwoAQueries_ReturnsBenchmarkAddressAndCountsEach()
    {
        await using FakeUpstreamDnsServer upstream = new();
        IPEndPoint endpoint = new(IPAddress.Loopback, upstream.Port);
        DnsQuestion question = new(
            DnsName.Parse("miss.bench.test"),
            DnsResourceRecordTypeEnum.A,
            DnsClassEnum.Internet
        );

        for (int count = 1; count <= 2; count++)
        {
            DnsMessage response = await QueryAsync(endpoint, question);

            Assert.Equal(DnsResponseCodeEnum.NoError, response.ResponseCode);
            Assert.Equal(question, Assert.Single(response.Questions));
            DnsResourceRecord record = Assert.Single(response.Answers);
            Assert.Equal(question.Name, record.Name);
            Assert.Equal(DnsResourceRecordTypeEnum.A, record.Type);
            Assert.Equal(new byte[] { 192, 0, 2, 77 }, record.Data);
            Assert.Equal(count, upstream.ReceivedCount);
        }
    }

    /// <summary>The configurable endpoint accepts UDP on IPv6 loopback.</summary>
    [Fact]
    public async Task Receive_Ipv6LoopbackEndpoint_ReturnsBenchmarkAddress()
    {
        if (!LocalAddresses.CanBind(IPAddress.IPv6Loopback))
            return;

        await using FakeUpstreamDnsServer upstream = new(new IPEndPoint(IPAddress.IPv6Loopback, 0));
        IPEndPoint endpoint = new(IPAddress.IPv6Loopback, upstream.Port);
        DnsQuestion question = new(
            DnsName.Parse("miss.bench.test"),
            DnsResourceRecordTypeEnum.A,
            DnsClassEnum.Internet
        );
        DnsMessage response = null;

        Exception failure = await Record.ExceptionAsync(async () =>
            response = await QueryAsync(endpoint, question)
        );

        Assert.Null(failure);
        Assert.Equal(new byte[] { 192, 0, 2, 77 }, Assert.Single(response.Answers).Data);
        Assert.Equal(1, upstream.ReceivedCount);
    }

    private static async Task<DnsMessage> QueryAsync(IPEndPoint endpoint, DnsQuestion question)
    {
        using UdpClient client = new(endpoint.AddressFamily);
        client.Connect(endpoint);
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(5));
        DnsMessage request = new() { Id = 123, Questions = { question } };
        await client.SendAsync(DnsMessageWriter.Write(request), timeout.Token);
        UdpReceiveResult result = await client.ReceiveAsync(timeout.Token);
        DnsMessage response = DnsMessageReader.Read(result.Buffer);

        Assert.True(response.IsResponse);
        Assert.Equal(request.Id, response.Id);
        return response;
    }
}
