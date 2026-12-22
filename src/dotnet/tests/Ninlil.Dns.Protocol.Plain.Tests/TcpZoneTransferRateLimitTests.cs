using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Server.Authoritative.Transfer;
using Ninlil.Dns.Server.Core.RateLimiting;
using Ninlil.Dns.Server.Core.Resolution;

// Define our namespace.
namespace Ninlil.Dns.Protocol.Plain.Tests;

/// <summary>
///     This class tests that <see cref="TcpDnsListener" /> applies the rate limiter to AXFR
///     queries. It uses a real listener on a loopback port with a fake limiter and a fake
///     <see cref="IZoneTransferService" /> that counts its calls.
/// </summary>
public sealed class TcpZoneTransferRateLimitTests
{
    /// <summary>
    ///     Checks that a rejected AXFR closes the client connection before the transfer service can
    ///     run.
    /// </summary>
    [Fact]
    public async Task ARateLimitedAxfr_ClosesTheConnectionWithoutAReplyOrCallingTheTransferService()
    {
        CountingTransferService service = new();
        await using TcpStreamTestHost host = await TcpStreamTestHost.StartAsync(
            TimeSpan.FromSeconds(30),
            service,
            new DenyingLimiter()
        );

        using TcpClient client = new(AddressFamily.InterNetwork);
        await client.ConnectAsync(IPAddress.Loopback, host.Port);
        NetworkStream stream = client.GetStream();
        await stream.WriteAsync(
            TcpStreamTestHost.BuildFrame(9, "zone.example.", DnsResourceRecordTypeEnum.Axfr)
        );

        Assert.Null(await TcpStreamTestHost.ReadMessageOrEndAsync(stream));
        Assert.Equal(0, service.Calls);
    }

    /// <summary>
    ///     Checks that an admitted AXFR reaches the transfer service once, sends its frame, and
    ///     closes the connection.
    /// </summary>
    [Fact]
    public async Task AnAxfrThePermissiveLimiterAllows_IsServedAndTheConnectionCloses()
    {
        CountingTransferService service = new();
        await using TcpStreamTestHost host = await TcpStreamTestHost.StartAsync(
            TimeSpan.FromSeconds(30),
            service,
            new AllowingLimiter()
        );

        using TcpClient client = new(AddressFamily.InterNetwork);
        await client.ConnectAsync(IPAddress.Loopback, host.Port);
        NetworkStream stream = client.GetStream();
        await stream.WriteAsync(
            TcpStreamTestHost.BuildFrame(9, "zone.example.", DnsResourceRecordTypeEnum.Axfr)
        );

        Assert.Equal(1, (await TcpStreamTestHost.ReadMessageOrEndAsync(stream)).Id);
        Assert.Null(await TcpStreamTestHost.ReadMessageOrEndAsync(stream));
        Assert.Equal(1, service.Calls);
    }

    /// <summary>
    ///     Isolates per-client denial so the AXFR test can check that dispatch never occurs.
    /// </summary>
    private sealed class DenyingLimiter : IDnsRateLimiter
    {
        /// <summary>
        ///     Denies every acquisition, independent of the source address.
        /// </summary>
        public ValueTask<bool> TryAcquireAsync(
            IPAddress remoteAddress,
            CancellationToken stoppingToken = default
        ) => ValueTask.FromResult(false);

        /// <summary>
        ///     Returns an allowed subnet decision so only the per-client gate can explain
        ///     rejection.
        /// </summary>
        public ValueTask<DnsSubnetRateLimitDecisionEnum> CheckSubnetLimitAsync(
            IPAddress remoteAddress,
            bool isUdp,
            CancellationToken stoppingToken = default
        ) => ValueTask.FromResult(DnsSubnetRateLimitDecisionEnum.Allow);
    }

    /// <summary>
    ///     Removes both limiter decisions from the success-path transfer fixture.
    /// </summary>
    private sealed class AllowingLimiter : IDnsRateLimiter
    {
        /// <summary>
        ///     Grants every acquisition so the transfer can reach the fake service.
        /// </summary>
        public ValueTask<bool> TryAcquireAsync(
            IPAddress remoteAddress,
            CancellationToken stoppingToken = default
        ) => ValueTask.FromResult(true);

        /// <summary>
        ///     Allows the subnet for either transport so the fixture admits the request.
        /// </summary>
        public ValueTask<DnsSubnetRateLimitDecisionEnum> CheckSubnetLimitAsync(
            IPAddress remoteAddress,
            bool isUdp,
            CancellationToken stoppingToken = default
        ) => ValueTask.FromResult(DnsSubnetRateLimitDecisionEnum.Allow);
    }

    /// <summary>
    ///     This service counts calls and yields one message with id 1.
    /// </summary>
    private sealed class CountingTransferService : IZoneTransferService
    {
        private int _calls;

        /// <summary>
        ///     Reports how often a transfer reaches the service.
        /// </summary>
        public int Calls => Volatile.Read(ref _calls);

        /// <summary>
        ///     Records dispatch and returns a single response frame for the AXFR client.
        /// </summary>
        public async IAsyncEnumerable<DnsMessage> CreateAxfrResponseAsync(
            DnsQueryContext context,
            [EnumeratorCancellation] CancellationToken stoppingToken = default
        )
        {
            Interlocked.Increment(ref _calls);
            await Task.CompletedTask;
            yield return new DnsMessage
            {
                Id = 1,
                IsResponse = true,
                ResponseCode = DnsResponseCodeEnum.NoError,
            };
        }

        /// <summary>
        ///     Uses the same counting response for the incremental transfer entry point.
        /// </summary>
        public IAsyncEnumerable<DnsMessage> CreateIxfrResponseAsync(
            DnsQueryContext context,
            CancellationToken stoppingToken = default
        ) => CreateAxfrResponseAsync(context, stoppingToken);
    }
}
