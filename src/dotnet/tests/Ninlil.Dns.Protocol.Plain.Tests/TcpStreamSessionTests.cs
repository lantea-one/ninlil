using System.Net;
using System.Net.Sockets;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Server.Core.Transport;

// Define our namespace.
namespace Ninlil.Dns.Protocol.Plain.Tests;

/// <summary>
///     This class tests <see cref="TcpDnsListener" /> through its
///     <see cref="FramedDnsStreamSession" /> on real loopback sockets with the real pipeline: a
///     client that pipelines queries and never reads, a client whose replies stall the socket,
///     and an ordinary client on another connection that must keep being answered. A gate in
///     the fake resolver (see <see cref="TcpStreamTestHost" />) holds queries so the number in
///     flight can be counted without timing.
/// </summary>
public sealed class TcpStreamSessionTests
{
    private static readonly TimeSpan NegativeWindow = TimeSpan.FromMilliseconds(300);

    /// <summary>
    ///     Checks that a pipelined client occupies exactly sixteen resolver slots before release,
    ///     another client can proceed, and all twenty replies arrive.
    /// </summary>
    [Fact]
    public async Task AClientThatPipelinesTwentyQueriesAndReadsNone_HasAtMostSixteenInFlight()
    {
        await using TcpStreamTestHost host = await TcpStreamTestHost.StartAsync(
            TimeSpan.FromSeconds(30)
        );
        using TcpClient greedy = await ConnectAsync(host.Port);
        NetworkStream greedyStream = greedy.GetStream();

        for (ushort id = 0; id < 20; id++)
            await greedyStream.WriteAsync(TcpStreamTestHost.BuildFrame(id, "slow.example."));

        for (
            int arrived = 0;
            arrived < FramedDnsStreamSession.MaxInFlightQueriesPerConnection;
            arrived++
        )
            await host.WaitForSlowQueryAsync();

        // The rest wait in the socket: the connection stopped reading at its limit.
        await Task.Delay(NegativeWindow);
        Assert.Equal(16, host.SlowInFlight);
        Assert.Equal(16, host.MaxSlowInFlight);

        // Another connection is answered while the first is at its limit.
        using TcpClient other = await ConnectAsync(host.Port);
        NetworkStream otherStream = other.GetStream();
        await otherStream.WriteAsync(TcpStreamTestHost.BuildFrame(500, "fast.example."));
        DnsMessage otherAnswer = await TcpStreamTestHost.ReadMessageOrEndAsync(otherStream);
        Assert.Equal(500, otherAnswer.Id);

        // Releasing the gate answers all twenty, including the four that waited.
        host.Gate.SetResult();
        HashSet<ushort> answered = [];

        for (int count = 0; count < 20; count++)
            answered.Add((await TcpStreamTestHost.ReadMessageOrEndAsync(greedyStream)).Id);

        Assert.Equal(20, answered.Count);
    }

    /// <summary>
    ///     Checks that a blocked TCP response reaches the write deadline while a separate
    ///     connection can still exchange queries.
    /// </summary>
    [Fact]
    public async Task AClientThatStopsReading_IsClosedAtTheWriteDeadline_WhileOthersAreAnswered()
    {
        await using TcpStreamTestHost host = await TcpStreamTestHost.StartAsync(
            TimeSpan.FromMilliseconds(500)
        );

        using TcpClient stalled = new(AddressFamily.InterNetwork) { ReceiveBufferSize = 4096 };
        await stalled.ConnectAsync(IPAddress.Loopback, host.Port);
        NetworkStream stalledStream = stalled.GetStream();

        // About 56 000 octets per reply. The client keeps sending queries and reads nothing:
        // once the socket buffers fill, the server's write stalls, it stops reading, and the
        // client's own writes block. The loop ends when the server closes the connection at the
        // write deadline, and a write then fails. 64 MiB of queries is far more than the
        // buffers on both ends can hold.
        byte[] oneFrame = TcpStreamTestHost.BuildFrame(1, "big.example.");
        byte[] batch = new byte[oneFrame.Length * 2000];

        for (int index = 0; index < 2000; index++)
            oneFrame.CopyTo(batch, index * oneFrame.Length);

        Task sender = Task.Run(async () =>
        {
            try
            {
                for (int round = 0; round < 1000; round++)
                    await stalledStream.WriteAsync(batch);

                Assert.Fail("The server never closed the connection.");
            }
            catch (IOException)
            {
                // The server closed the connection.
            }
        });

        // Other clients are answered while the first one is stuck.
        await AssertAnsweredOnANewConnectionAsync(host.Port, 77);

        // The sender only stops when the server closes the connection at the write deadline.
        await sender.WaitAsync(TimeSpan.FromSeconds(30));

        // The client finally reads: what the server had already written arrives, and then the
        // server has closed the connection (the stall hit the deadline) instead of waiting.
        byte[] buffer = new byte[64 * 1024];
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(30));
        long total = 0;

        try
        {
            int read;

            while ((read = await stalledStream.ReadAsync(buffer, timeout.Token)) > 0)
                total += read;
        }
        catch (IOException)
        {
            // A reset ends the stream just as well as an orderly close.
        }

        // The freed connection leaves the server able to answer new clients.
        await AssertAnsweredOnANewConnectionAsync(host.Port, 78);
    }

    /// <summary>
    ///     This method sends a query on a new connection and asserts the reply. The host's idle
    ///     timeout is short (500 ms) because it is also the write deadline under test, and it
    ///     starts when the listener accepts the connection. On a loaded machine the query can
    ///     reach the listener after it, and the listener then closes the connection unanswered,
    ///     so the exchange retries on a new connection, up to <see cref="TcpStreamTestHost.MaxFreshConnectionAttempts" /> times.
    /// </summary>
    private static async Task AssertAnsweredOnANewConnectionAsync(int port, ushort id)
    {
        for (int attempt = 1; attempt <= TcpStreamTestHost.MaxFreshConnectionAttempts; attempt++)
        {
            using TcpClient client = await ConnectAsync(port);
            NetworkStream stream = client.GetStream();

            try
            {
                await stream.WriteAsync(TcpStreamTestHost.BuildFrame(id, "fast.example."));
            }
            catch (IOException)
            {
                // The listener already closed the connection for being idle.
                continue;
            }

            DnsMessage reply = await TcpStreamTestHost.ReadMessageOrEndAsync(stream);

            if (reply is null)
                continue;

            Assert.Equal(id, reply.Id);
            return;
        }

        Assert.Fail(
            $"No query was answered in {TcpStreamTestHost.MaxFreshConnectionAttempts} attempts."
        );
    }

    private static async Task<TcpClient> ConnectAsync(int port)
    {
        TcpClient client = new(AddressFamily.InterNetwork);
        await client.ConnectAsync(IPAddress.Loopback, port);
        return client;
    }
}
