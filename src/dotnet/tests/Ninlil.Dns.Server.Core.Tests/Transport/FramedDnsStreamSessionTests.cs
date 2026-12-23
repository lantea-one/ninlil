using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Threading.Channels;
using Microsoft.Extensions.Logging.Abstractions;
using Ninlil.Dns.Server.Core.Pipeline;
using Ninlil.Dns.Server.Core.Transport;

// Define our namespace.
namespace Ninlil.Dns.Server.Core.Tests.Transport;

/// <summary>
///     This class tests <see cref="FramedDnsStreamSession" /> over real loopback sockets. A
///     handler stands in for the pipeline: it parks each received message's responder and drop
///     notifier, and the test completes them when it chooses, so the order of events is set by
///     the test and not by timing. Receive and send buffers are shrunk where a test needs a peer
///     that stalls the writer. A short idle timeout doubles as the write deadline, and the few
///     negative checks (nothing happens) wait a fixed short window.
/// </summary>
public sealed class FramedDnsStreamSessionTests
{
    private static readonly TimeSpan SafetyTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan NegativeWindow = TimeSpan.FromMilliseconds(250);

    /// <summary>
    ///     This method polls <paramref name="condition" /> until it holds, for at most
    ///     <see cref="SafetyTimeout" />. It is for state a background task changes after the
    ///     event the test already saw, where no signal is exposed.
    /// </summary>
    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using CancellationTokenSource timeout = new(SafetyTimeout);

        while (!condition() && !timeout.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromMilliseconds(5), timeout.Token);
            }
            catch (OperationCanceledException) { }
        }
    }

    /// <summary>
    ///     The session stops admitting frames once sixteen requests are outstanding on a stalled
    ///     connection.
    /// </summary>
    [Fact]
    public async Task APeerThatNeverReads_CannotHoldMoreThanSixteenQueriesInFlight()
    {
        await using Harness harness = await Harness.StartAsync(TimeSpan.FromSeconds(30));

        for (int id = 0; id < 20; id++)
            await harness.SendFrameAsync(id, 8);

        for (int count = 0; count < FramedDnsStreamSession.MaxInFlightQueriesPerConnection; count++)
            await harness.ReceiveAsync();

        Assert.Equal(16, harness.Session.InFlightQueries);

        // The other four frames stay unread while all slots are in use.
        Assert.False(harness.TryReceiveNow(out _));
        await Task.Delay(NegativeWindow);
        Assert.False(harness.TryReceiveNow(out _));
        Assert.Equal(16, harness.Session.InFlightQueries);
    }

    /// <summary>
    ///     Reporting a dropped request frees room to admit the seventeenth frame without exceeding
    ///     the limit.
    /// </summary>
    [Fact]
    public async Task ADroppedQuery_ReleasesItsSlotAndTheNextFrameIsRead()
    {
        await using Harness harness = await Harness.StartAsync(TimeSpan.FromSeconds(30));

        for (int id = 0; id < 17; id++)
            await harness.SendFrameAsync(id, 8);

        List<ReceivedQuery> received = [];

        for (int count = 0; count < 16; count++)
            received.Add(await harness.ReceiveAsync());

        received[3].Drop(DnsQueryDropReasonEnum.RateLimited);

        ReceivedQuery seventeenth = await harness.ReceiveAsync();
        Assert.Equal(16, BinaryPrimitives.ReadUInt16BigEndian(seventeenth.Message));
        Assert.Equal(16, harness.Session.InFlightQueries);
    }

    /// <summary>
    ///     A blocked response write eventually cancels the session and releases its admission
    ///     slots.
    /// </summary>
    [Fact]
    public async Task APeerThatStopsReading_HitsTheWriteDeadline_AndFreesEverySlot()
    {
        // The idle timeout is also the read-idle limit and the write deadline, so a scheduler
        // stall longer than it while the 20 frames arrive or the replies are queued would end the
        // session before the test has queued them. One second leaves room for that and still
        // keeps the test fast.
        await using Harness harness = await Harness.StartAsync(
            TimeSpan.FromSeconds(1),
            shrinkBuffers: true
        );

        for (int id = 0; id < 20; id++)
            await harness.SendFrameAsync(id, 8);

        List<ReceivedQuery> received = [];

        for (int count = 0; count < 16; count++)
            received.Add(await harness.ReceiveAsync());

        // Each responder only queues, however much the peer is behind: the call returns an
        // already completed task, which no stalled peer could cause, whatever the machine speed.
        byte[] large = new byte[60_000];

        foreach (ReceivedQuery query in received)
        {
            ValueTask responded = query.Respond(large);
            Assert.True(responded.IsCompletedSuccessfully);
        }

        // Nothing reads the reply, so the writer misses its deadline and ends the session.
        await harness.RunTask.WaitAsync(SafetyTimeout);

        Assert.Equal(0, harness.Session.InFlightQueries);
        Assert.True(harness.Session.Lifetime.IsCancellationRequested);
    }

    /// <summary>
    ///     One blocked writer cannot prevent a separate connection from delivering its reply.
    /// </summary>
    [Fact]
    public async Task AStalledConnection_DoesNotStopAnotherConnectionFromBeingAnswered()
    {
        await using Harness stalled = await Harness.StartAsync(
            TimeSpan.FromSeconds(30),
            shrinkBuffers: true
        );
        await using Harness healthy = await Harness.StartAsync(TimeSpan.FromSeconds(30));

        for (int id = 0; id < 16; id++)
            await stalled.SendFrameAsync(id, 8);

        for (int count = 0; count < 16; count++)
        {
            ReceivedQuery query = await stalled.ReceiveAsync();
            await query.Respond(new byte[60_000]);
        }

        await healthy.SendFrameAsync(7, 8);
        ReceivedQuery other = await healthy.ReceiveAsync();
        await other.Respond([1, 2, 3]);

        Assert.Equal([1, 2, 3], await healthy.ReadFrameAsync());
    }

    /// <summary>
    ///     Replies can finish in a different order from requests without interleaving their frame
    ///     bytes.
    /// </summary>
    [Fact]
    public async Task RepliesFinishedOutOfOrder_AreEachFramedCorrectly()
    {
        await using Harness harness = await Harness.StartAsync(TimeSpan.FromSeconds(30));

        for (int id = 0; id < 3; id++)
            await harness.SendFrameAsync(id, 8);

        ReceivedQuery first = await harness.ReceiveAsync();
        ReceivedQuery second = await harness.ReceiveAsync();
        ReceivedQuery third = await harness.ReceiveAsync();

        await third.Respond(Enumerable.Repeat((byte)3, 300).ToArray());
        await first.Respond(Enumerable.Repeat((byte)1, 5).ToArray());
        await second.Respond(Enumerable.Repeat((byte)2, 70_00).ToArray());

        Assert.Equal(Enumerable.Repeat((byte)3, 300).ToArray(), await harness.ReadFrameAsync());
        Assert.Equal(Enumerable.Repeat((byte)1, 5).ToArray(), await harness.ReadFrameAsync());
        Assert.Equal(Enumerable.Repeat((byte)2, 70_00).ToArray(), await harness.ReadFrameAsync());

        // The writer releases a frame's slot after it has written and flushed, so the client can
        // read the last frame before the slots are back. Waiting for the count is the signal.
        await WaitUntilAsync(() => harness.Session.InFlightQueries == 0);
        Assert.Equal(0, harness.Session.InFlightQueries);
    }

    /// <summary>
    ///     The idle deadline stops reading, but an admitted response still reaches the client
    ///     before closure.
    /// </summary>
    [Fact]
    public async Task AnIdleConnectionWithAQueryInFlight_StillDeliversTheAnswer_ThenCloses()
    {
        // The idle timeout is also the drain bound, which starts when the read side goes idle.
        // The test answers right after the idle signal, so the whole bound is its margin.
        IdleReadWatcher watcher = new();
        await using Harness harness = await Harness.StartAsync(
            TimeSpan.FromSeconds(2),
            wrapServerStream: inner => new IdleSignalStream(inner, watcher)
        );

        await harness.SendFrameAsync(1, 8);
        ReceivedQuery query = await harness.ReceiveAsync();

        // The read side has gone idle: the session now waits for the outstanding query.
        await watcher.Idle.WaitAsync(SafetyTimeout);
        Assert.False(harness.RunTask.IsCompleted);

        await query.Respond([9, 9]);
        Assert.Equal([9, 9], await harness.ReadFrameAsync());
        await harness.RunTask.WaitAsync(SafetyTimeout);

        // The server closed the connection: the client reads the end of the stream.
        Assert.Null(await harness.ReadFrameOrEndAsync());
    }

    /// <summary>
    ///     An unanswered request cannot keep the session alive indefinitely after the drain
    ///     starts.
    /// </summary>
    [Fact]
    public async Task AQueryThatNeverAnswers_DoesNotHoldTheConnectionPastTheDrainBound()
    {
        // The idle timeout is also the drain bound. A scheduler stall longer than it before the
        // test shuts the client down would end the session before the test checks the in-flight
        // count, so it is one second, which still keeps the test fast.
        await using Harness harness = await Harness.StartAsync(TimeSpan.FromSeconds(1));

        await harness.SendFrameAsync(1, 8);
        await harness.SendFrameAsync(2, 8);
        await harness.ReceiveAsync();
        await harness.ReceiveAsync();
        Assert.Equal(2, harness.Session.InFlightQueries);

        // The client is gone, and the pipeline never reports either query.
        harness.Client.Client.Shutdown(SocketShutdown.Send);

        // The session gives up after the idle timeout instead of waiting until shutdown.
        await harness.RunTask.WaitAsync(SafetyTimeout);

        Assert.True(harness.Session.Lifetime.IsCancellationRequested);
        Assert.Equal(0, harness.Session.InFlightQueries);
        Assert.Null(await harness.ReadFrameOrEndAsync());
    }

    /// <summary>
    ///     A client that closes its send side can still receive the answer to an admitted request.
    /// </summary>
    [Fact]
    public async Task AClientThatClosesItsSide_StillGetsTheOutstandingAnswer()
    {
        await using Harness harness = await Harness.StartAsync(TimeSpan.FromSeconds(30));

        await harness.SendFrameAsync(1, 8);
        ReceivedQuery query = await harness.ReceiveAsync();
        harness.Client.Client.Shutdown(SocketShutdown.Send);

        await query.Respond([5]);

        Assert.Equal([5], await harness.ReadFrameAsync());
        await harness.RunTask.WaitAsync(SafetyTimeout);
    }

    /// <summary>
    ///     Abort clears every outstanding slot and late reply callbacks cannot resurrect the
    ///     session or create unobserved failures.
    /// </summary>
    [Fact]
    public async Task AbortWithQueriesInFlight_ReleasesEverySlot_AndLateRepliesAreIgnoredQuietly()
    {
        List<Exception> unobserved = [];
        EventHandler<UnobservedTaskExceptionEventArgs> hook = (_, args) =>
        {
            // The event is process-wide; only exceptions that came through the session count.
            if (args.Exception.ToString().Contains(nameof(FramedDnsStreamSession)))
                lock (unobserved)
                    unobserved.Add(args.Exception);
        };
        TaskScheduler.UnobservedTaskException += hook;

        try
        {
            Harness harness = await Harness.StartAsync(TimeSpan.FromSeconds(30));
            List<ReceivedQuery> received = [];

            for (int id = 0; id < 5; id++)
                await harness.SendFrameAsync(id, 8);

            for (int count = 0; count < 5; count++)
                received.Add(await harness.ReceiveAsync());

            await received[0].Respond([1]);
            Assert.Equal(5, harness.Session.InFlightQueries);

            harness.Session.Abort();
            await harness.RunTask.WaitAsync(SafetyTimeout);

            Assert.Equal(0, harness.Session.InFlightQueries);

            // The pipeline finishes after the connection is gone.
            await received[1].Respond([2]);
            received[2].Drop(DnsQueryDropReasonEnum.Failed);
            Assert.Equal(0, harness.Session.DroppedResponseCount);

            await harness.DisposeAsync();

            for (int round = 0; round < 3; round++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }

            lock (unobserved)
                Assert.Empty(unobserved);
        }
        finally
        {
            TaskScheduler.UnobservedTaskException -= hook;
        }
    }

    /// <summary>
    ///     Canceling the host token ends the session and clears outstanding query slots.
    /// </summary>
    [Fact]
    public async Task HostShutdown_EndsTheSession_AndReleasesEverySlot()
    {
        using CancellationTokenSource stopping = new();
        await using Harness harness = await Harness.StartAsync(
            TimeSpan.FromSeconds(30),
            stopping: stopping.Token
        );

        for (int id = 0; id < 3; id++)
            await harness.SendFrameAsync(id, 8);

        for (int count = 0; count < 3; count++)
            await harness.ReceiveAsync();

        await stopping.CancelAsync();
        await harness.RunTask.WaitAsync(SafetyTimeout);

        Assert.Equal(0, harness.Session.InFlightQueries);
    }

    /// <summary>
    ///     A reply larger than the frame format accepts increments the dropped-response count and
    ///     releases its slot.
    /// </summary>
    [Fact]
    public async Task AReplyThatDoesNotFitAFrame_IsDiscardedAndCounted()
    {
        await using Harness harness = await Harness.StartAsync(TimeSpan.FromSeconds(30));

        await harness.SendFrameAsync(1, 8);
        ReceivedQuery query = await harness.ReceiveAsync();

        await query.Respond(new byte[70_000]);

        Assert.Equal(1, harness.Session.DroppedResponseCount);
        Assert.Equal(0, harness.Session.InFlightQueries);
    }

    /// <summary>
    ///     Explicitly queued replies appear in order and reach the client before the handler
    ///     closes the session.
    /// </summary>
    [Fact]
    public async Task SendAsync_WritesFramesInOrder_AndCloseAfterDrainFlushesThemBeforeClosing()
    {
        await using Harness harness = await Harness.StartAsync(
            TimeSpan.FromSeconds(30),
            handler: async (message, session, token) =>
            {
                for (byte part = 1; part <= 3; part++)
                    await session.SendAsync(new byte[] { part, part }, token);

                return FrameOutcomeEnum.CloseAfterDrain;
            }
        );

        await harness.SendFrameAsync(1, 8);

        Assert.Equal([1, 1], await harness.ReadFrameAsync());
        Assert.Equal([2, 2], await harness.ReadFrameAsync());
        Assert.Equal([3, 3], await harness.ReadFrameAsync());
        Assert.Null(await harness.ReadFrameOrEndAsync());
        await harness.RunTask.WaitAsync(SafetyTimeout);
    }

    /// <summary>
    ///     The close marker distinguishes an explicit drain request from peer closure and an idle
    ///     deadline.
    /// </summary>
    [Fact]
    public async Task ClosedAfterDrain_IsFalseAfterAPeerCloseAndAnIdleTimeout_TrueAfterAHandlerClose()
    {
        // The client closes its side at a frame boundary.
        await using (Harness peerClose = await Harness.StartAsync(TimeSpan.FromSeconds(30)))
        {
            peerClose.Client.Client.Shutdown(SocketShutdown.Send);
            await peerClose.RunTask.WaitAsync(SafetyTimeout);
            Assert.False(peerClose.Session.ClosedAfterDrain);
        }

        // The client sends nothing and the idle timeout ends the session.
        await using (Harness idle = await Harness.StartAsync(TimeSpan.FromMilliseconds(200)))
        {
            await idle.RunTask.WaitAsync(SafetyTimeout);
            Assert.False(idle.Session.ClosedAfterDrain);
        }

        // A handler asks to close.
        await using (
            Harness handlerClose = await Harness.StartAsync(
                TimeSpan.FromSeconds(30),
                handler: (message, session, token) =>
                    Task.FromResult(FrameOutcomeEnum.CloseAfterDrain)
            )
        )
        {
            await handlerClose.SendFrameAsync(1, 8);
            await handlerClose.RunTask.WaitAsync(SafetyTimeout);
            Assert.True(handlerClose.Session.ClosedAfterDrain);
        }
    }

    /// <summary>
    ///     The handler's drain request preserves the accepted reply and suppresses reading another
    ///     frame.
    /// </summary>
    [Fact]
    public async Task EnqueuedAndCloseAfterDrain_WaitsForTheReplyThenClosesWithoutReadingFurther()
    {
        int handled = 0;
        TaskCompletionSource<DnsResponseSenderAsync> responder = new(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        await using Harness harness = await Harness.StartAsync(
            TimeSpan.FromSeconds(30),
            handler: (message, session, token) =>
            {
                Interlocked.Increment(ref handled);
                responder.TrySetResult(session.CreateResponder());
                return Task.FromResult(FrameOutcomeEnum.EnqueuedAndCloseAfterDrain);
            }
        );

        await harness.SendFrameAsync(1, 8);
        await harness.SendFrameAsync(2, 8);
        DnsResponseSenderAsync respond = await responder.Task.WaitAsync(SafetyTimeout);

        // The reply is still owed, so the session neither returns nor reads the second frame.
        await Task.Delay(NegativeWindow);
        Assert.False(harness.RunTask.IsCompleted);

        await respond(new byte[] { 7, 7, 7 }, CancellationToken.None);

        Assert.Equal([7, 7, 7], await harness.ReadFrameAsync());
        Assert.Null(await harness.ReadFrameOrEndAsync());
        await harness.RunTask.WaitAsync(SafetyTimeout);
        Assert.Equal(1, Volatile.Read(ref handled));
    }

    /// <summary>
    ///     Transfer cancellation respects the separate duration limit and an explicit connection
    ///     abort.
    /// </summary>
    [Fact]
    public async Task TheTransferToken_IsCancelledAtItsLimit_AndByAnAbort()
    {
        await using Harness harness = await Harness.StartAsync(TimeSpan.FromSeconds(30));

        using CancellationTokenSource limited = harness.Session.CreateTransferTokenSource(
            TimeSpan.FromMilliseconds(200)
        );

        // The two-hour limit is far from reached after the short one has passed.
        using CancellationTokenSource transfer = harness.Session.CreateTransferTokenSource(
            FramedDnsStreamSession.MaxTransferDuration
        );
        Assert.Equal(TimeSpan.FromHours(2), FramedDnsStreamSession.MaxTransferDuration);

        // The limit fires on a timer; wait for the token instead of a delay that a loaded timer
        // thread could order before it.
        await WaitUntilAsync(() => limited.IsCancellationRequested);
        Assert.True(limited.IsCancellationRequested);
        Assert.False(transfer.IsCancellationRequested);

        harness.Session.Abort();
        Assert.True(transfer.IsCancellationRequested);
    }

    /// <summary>
    ///     This class is a one-shot signal that the session's read side went idle. A test passes
    ///     it to an <see cref="IdleSignalStream" /> and awaits <see cref="Idle" />.
    /// </summary>
    private sealed class IdleReadWatcher
    {
        private readonly TaskCompletionSource _idle = new(
            TaskCreationOptions.RunContinuationsAsynchronously
        );

        /// <summary>
        ///     Completes when the stream observes the fixture's idle signal.
        /// </summary>
        public Task Idle => _idle.Task;

        /// <summary>
        ///     Notifies the harness that the session's idle condition has been observed.
        /// </summary>
        public void SignalIdle() => _idle.TrySetResult();
    }

    /// <summary>
    ///     This class wraps the server-side stream so a test can see the idle timeout fire. The
    ///     session reads through <see cref="ReadAsync(Memory{byte}, CancellationToken)" />; when
    ///     that read ends in <see cref="OperationCanceledException" /> the idle token was
    ///     cancelled and the watcher is signalled before the exception goes on. Every other
    ///     member passes straight through to the inner stream.
    /// </summary>
    private sealed class IdleSignalStream(Stream inner, IdleReadWatcher watcher) : Stream
    {
        /// <summary>
        ///     Reports whether the decorated stream can read.
        /// </summary>
        public override bool CanRead => inner.CanRead;

        /// <summary>
        ///     The network stream cannot seek to a previously read frame.
        /// </summary>
        public override bool CanSeek => false;

        /// <summary>
        ///     Reports whether the decorated stream can write.
        /// </summary>
        public override bool CanWrite => inner.CanWrite;

        /// <summary>
        ///     The transport has no fixed length to report.
        /// </summary>
        public override long Length => throw new NotSupportedException();

        /// <summary>
        ///     The transport exposes no seek position to read or set.
        /// </summary>
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        /// <summary>
        ///     Reads from the underlying transport while exposing the fixture's observation of
        ///     idle cancellation.
        /// </summary>
        public override async ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default
        )
        {
            try
            {
                return await inner.ReadAsync(buffer, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                watcher.SignalIdle();
                throw;
            }
        }

        /// <summary>
        ///     Delegates a synchronous read to the decorated transport.
        /// </summary>
        public override int Read(byte[] buffer, int offset, int count) =>
            inner.Read(buffer, offset, count);

        /// <summary>
        ///     Asynchronously forwards response bytes to the actual loopback stream.
        /// </summary>
        public override ValueTask WriteAsync(
            ReadOnlyMemory<byte> buffer,
            CancellationToken cancellationToken = default
        ) => inner.WriteAsync(buffer, cancellationToken);

        /// <summary>
        ///     Delegates a synchronous write to the decorated transport.
        /// </summary>
        public override void Write(byte[] buffer, int offset, int count) =>
            inner.Write(buffer, offset, count);

        /// <summary>
        ///     Flushes the underlying transport asynchronously.
        /// </summary>
        public override Task FlushAsync(CancellationToken cancellationToken) =>
            inner.FlushAsync(cancellationToken);

        /// <summary>
        ///     Flushes the underlying transport synchronously.
        /// </summary>
        public override void Flush() => inner.Flush();

        /// <summary>
        ///     Rejects seek because the fixture wraps a sequential network stream.
        /// </summary>
        public override long Seek(long offset, SeekOrigin origin) =>
            throw new NotSupportedException();

        /// <summary>
        ///     Rejects resizing because the fixture wraps a live connection.
        /// </summary>
        public override void SetLength(long value) => throw new NotSupportedException();

        /// <summary>
        ///     Disposes the wrapped stream when the fixture releases the wrapper.
        /// </summary>
        protected override void Dispose(bool disposing)
        {
            if (disposing)
                inner.Dispose();

            base.Dispose(disposing);
        }
    }

    /// <summary>
    ///     This record is one message the harness handler received, with the callbacks the
    ///     session created for it.
    /// </summary>
    private sealed record ReceivedQuery(
        byte[] Message,
        DnsResponseSenderAsync Responder,
        DnsQueryDropNotifier Drop
    )
    {
        /// <summary>
        ///     Feeds the supplied bytes to this request's response callback.
        /// </summary>
        public ValueTask Respond(byte[] responseBytes) => Responder(responseBytes, default);
    }

    /// <summary>
    ///     This class owns a client, an accepted server socket and a running session between
    ///     them. Its default handler parks each message as a <see cref="ReceivedQuery" />.
    /// </summary>
    private sealed class Harness : IAsyncDisposable
    {
        private readonly Channel<ReceivedQuery> _received =
            Channel.CreateUnbounded<ReceivedQuery>();
        private Socket _serverSocket;
        private NetworkStream _clientStream;

        /// <summary>
        ///     The loopback peer that sends requests and reads framed replies.
        /// </summary>
        public TcpClient Client { get; private set; }

        /// <summary>
        ///     The server-side session whose progress and lifetime the test observes.
        /// </summary>
        public FramedDnsStreamSession Session { get; private set; }

        /// <summary>
        ///     The task that completes when the frame reader and response writer finish.
        /// </summary>
        public Task RunTask { get; private set; }

        /// <summary>
        ///     Establishes the loopback stream pair and starts a session with the requested idle
        ///     and buffer behavior.
        /// </summary>
        public static async Task<Harness> StartAsync(
            TimeSpan idleTimeout,
            bool shrinkBuffers = false,
            CancellationToken stopping = default,
            Func<Stream, Stream> wrapServerStream = null,
            Func<
                byte[],
                FramedDnsStreamSession,
                CancellationToken,
                Task<FrameOutcomeEnum>
            > handler = null
        )
        {
            Harness harness = new();
            using TcpListener listener = new(IPAddress.Loopback, 0);
            listener.Start();

            harness.Client = new TcpClient(AddressFamily.InterNetwork);

            if (shrinkBuffers)
                harness.Client.ReceiveBufferSize = 4096;

            Task<Socket> accept = listener.AcceptSocketAsync();
            await harness.Client.ConnectAsync(
                IPAddress.Loopback,
                ((IPEndPoint)listener.LocalEndpoint).Port
            );
            harness._serverSocket = await accept;
            harness._clientStream = harness.Client.GetStream();

            if (shrinkBuffers)
                harness._serverSocket.SendBufferSize = 4096;

            Stream serverStream = new NetworkStream(harness._serverSocket, ownsSocket: false);

            if (wrapServerStream != null)
                serverStream = wrapServerStream(serverStream);

            harness.Session = new FramedDnsStreamSession(
                serverStream,
                IPAddress.Loopback,
                idleTimeout,
                NullLogger.Instance,
                stopping
            );

            harness.RunTask = harness.RunAndCloseAsync(
                handler
                    ?? (
                        (message, session, _) =>
                        {
                            harness._received.Writer.TryWrite(
                                new ReceivedQuery(
                                    message,
                                    session.CreateResponder(),
                                    session.CreateDropNotifier()
                                )
                            );
                            return Task.FromResult(FrameOutcomeEnum.Enqueued);
                        }
                    )
            );

            return harness;
        }

        /// <summary>
        ///     This method sends one frame whose first two octets are <paramref name="id" />.
        /// </summary>
        public async Task SendFrameAsync(int id, int length)
        {
            byte[] frame = new byte[2 + length];
            BinaryPrimitives.WriteUInt16BigEndian(frame, (ushort)length);
            BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(2), (ushort)id);
            await _clientStream.WriteAsync(frame);
        }

        /// <summary>
        ///     Waits for the dispatch callback to deliver a query before the fixture deadline.
        /// </summary>
        public async Task<ReceivedQuery> ReceiveAsync()
        {
            using CancellationTokenSource timeout = new(SafetyTimeout);
            return await _received.Reader.ReadAsync(timeout.Token);
        }

        /// <summary>
        ///     Inspects the dispatch queue without waiting for another request to arrive.
        /// </summary>
        public bool TryReceiveNow(out ReceivedQuery query) => _received.Reader.TryRead(out query);

        /// <summary>
        ///     Reads a complete client-side response frame and treats early EOF as a test failure.
        /// </summary>
        public async Task<byte[]> ReadFrameAsync() =>
            await ReadFrameOrEndAsync() ?? throw new EndOfStreamException();

        /// <summary>
        ///     This method reads one frame, or returns <see langword="null" /> when the server
        ///     closed the connection.
        /// </summary>
        public async Task<byte[]> ReadFrameOrEndAsync()
        {
            using CancellationTokenSource timeout = new(SafetyTimeout);
            NetworkStream stream = _clientStream;
            byte[] prefix = new byte[2];

            try
            {
                await stream.ReadExactlyAsync(prefix, timeout.Token);
                byte[] frame = new byte[BinaryPrimitives.ReadUInt16BigEndian(prefix)];
                await stream.ReadExactlyAsync(frame, timeout.Token);
                return frame;
            }
            catch (EndOfStreamException)
            {
                return null;
            }
            catch (IOException)
            {
                return null;
            }
        }

        /// <summary>
        ///     This method runs the session and then closes the server socket, as the listeners
        ///     do, so the client can see the connection end.
        /// </summary>
        private async Task RunAndCloseAsync(
            Func<byte[], FramedDnsStreamSession, CancellationToken, Task<FrameOutcomeEnum>> handler
        )
        {
            try
            {
                await Session.RunAsync(handler);
            }
            finally
            {
                // The listeners close this way after a drained close; a plain Close with the
                // client's unread second frame on the socket is a reset, and on Windows it
                // destroys the reply the client has not read yet.
                if (Session.ClosedAfterDrain)
                    await LingeringSocketClose.CloseAsync(
                        _serverSocket,
                        TimeSpan.FromMilliseconds(200),
                        CancellationToken.None
                    );
                else
                    _serverSocket.Close();
            }
        }

        /// <summary>
        ///     Aborts the session and gives its processing task time to finish before releasing
        ///     resources.
        /// </summary>
        public async ValueTask DisposeAsync()
        {
            Session.Abort();
            await RunTask.WaitAsync(SafetyTimeout);
            Client.Dispose();
            _serverSocket.Dispose();
        }
    }
}
