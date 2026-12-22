using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

// Define our namespace.
namespace Ninlil.Dhcp.Server.Tftp.Tests;

/// <summary>
///     This class tests how <see cref="TftpServer" /> handles and reports transfer problems over
///     loopback UDP: a failing transfer socket, transfers the client never acknowledges, a client
///     Error and refused paths. Each problem must be counted into one Warning summary per report
///     interval, never one Warning each. A <see cref="ManualTimeProvider" /> moves the report
///     interval, so no test waits for it. A short retransmit timeout and zero retransmissions end
///     the unacknowledged transfers quickly, and the tests poll for the outcome instead of
///     sleeping.
/// </summary>
public sealed class TftpServerProblemSummaryTests : IAsyncLifetime
{
    private static readonly TimeSpan ReportInterval = TimeSpan.FromMinutes(1);

    private readonly string _rootDirectory = Path.Combine(
        Path.GetTempPath(),
        $"ninlil-tftp-problems-root-{Guid.NewGuid()}"
    );

    private readonly CapturingTftpLogger _logger = new();
    private readonly ManualTimeProvider _clock = new();
    private TftpServer _server;

    /// <inheritdoc />
    public Task InitializeAsync()
    {
        Directory.CreateDirectory(_rootDirectory);
        File.WriteAllBytes(Path.Combine(_rootDirectory, "file.bin"), new byte[100]);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public async Task DisposeAsync()
    {
        if (_server is not null)
            await _server.StopAsync(CancellationToken.None);

        if (Directory.Exists(_rootDirectory))
            Directory.Delete(_rootDirectory, recursive: true);
    }

    /// <summary>
    ///     A failed socket allocation releases the transfer slot for another read and contributes one
    ///     failure to the summary.
    /// </summary>
    [Fact]
    public async Task ReadRequest_WhenTheTransferSocketCannotBeCreated_FreesTheSlotAndIsSummarized()
    {
        // One global slot, so a leaked slot would block the following request for good.
        await StartServerAsync(maxConcurrentTransfers: 1, maxTransfersPerClient: 4);
        _server.TransferSocketFactory = () =>
            throw new SocketException((int)SocketError.TooManyOpenSockets);

        using UdpClient failing = new(new IPEndPoint(IPAddress.Loopback, 0));
        await failing.SendAsync(TftpTestClient.BuildReadRequest("file.bin"), ServerEndPoint());
        // The Debug entry shows that the failure happened before the factory is replaced.
        await TftpTestClient.PollAsync(() => _logger.Contains(LogLevel.Debug, "socket failure"));
        await TftpTestClient.PollAsync(() => _server.ActiveTransferCount == 0);

        // A working factory serves the next request, which proves the slot came back. The
        // request may arrive before the slot is released and then it is dropped silently, so it
        // is resent until it is answered.
        _server.TransferSocketFactory = () =>
            new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        using UdpClient working = new(new IPEndPoint(IPAddress.Loopback, 0));
        Assert.NotNull(
            await TftpTestClient.RequestUntilAnsweredAsync(working, ServerEndPoint(), "file.bin")
        );

        await TriggerReportAsync();

        string warning = Assert.Single(ProblemWarnings());
        Assert.Contains("1 transfer socket failures", warning);
    }

    /// <summary>
    ///     Ten unacknowledged transfers produce a single warning with their combined count.
    /// </summary>
    [Fact]
    public async Task ReadRequests_ThatAreNeverAcknowledged_AreSummarizedInOneWarning()
    {
        await StartServerAsync(
            maxConcurrentTransfers: 50,
            maxTransfersPerClient: 10,
            retransmitTimeout: TimeSpan.FromMilliseconds(100),
            maxRetransmissions: 0
        );

        List<UdpClient> clients = [];
        try
        {
            for (int i = 0; i < 10; i++)
            {
                UdpClient client = new(new IPEndPoint(IPAddress.Loopback, 0));
                clients.Add(client);
                await client.SendAsync(
                    TftpTestClient.BuildReadRequest("file.bin"),
                    ServerEndPoint()
                );
                await client.ReceiveAsync().WaitAsync(TimeSpan.FromSeconds(5));
            }

            // Each transfer counts its problem before it ends, so no active transfer left means
            // all ten are counted.
            await TftpTestClient.PollAsync(() => _server.ActiveTransferCount == 0);
        }
        finally
        {
            foreach (UdpClient client in clients)
                client.Dispose();
        }

        await TriggerReportAsync();

        // The one Warning is the only one: no Warning is logged for each transfer.
        string warning = Assert.Single(_logger.Warnings());
        Assert.Contains("10 transfers without an acknowledgment", warning);
    }

    /// <summary>
    ///     Five refused paths appear in one warning without inflating the missing acknowledgment count.
    /// </summary>
    [Fact]
    public async Task ReadRequests_ForRefusedPaths_AreSummarizedInOneWarning()
    {
        await StartServerAsync(maxConcurrentTransfers: 50, maxTransfersPerClient: 10);

        string[] names = ["../a", "../b", @"..\..\etc\passwd", "x/../../c", @"..\d"];
        foreach (string name in names)
        {
            using UdpClient client = new(new IPEndPoint(IPAddress.Loopback, 0));
            await client.SendAsync(TftpTestClient.BuildReadRequest(name), ServerEndPoint());
            // The Access Violation reply shows that the request was handled.
            await client.ReceiveAsync().WaitAsync(TimeSpan.FromSeconds(5));
        }

        await TftpTestClient.PollAsync(() => _server.ActiveTransferCount == 0);
        await TriggerReportAsync();

        string warning = Assert.Single(_logger.Warnings());
        Assert.Contains("5 requests with a refused path", warning);
        Assert.Contains("0 transfers without an acknowledgment", warning);
    }

    /// <summary>
    ///     A client ERROR ends the transfer quietly and contributes one abort to the next summary.
    /// </summary>
    [Fact]
    public async Task ReadRequest_AbortedByAClientError_IsSummarizedNotWarnedEach()
    {
        await StartServerAsync(
            maxConcurrentTransfers: 50,
            maxTransfersPerClient: 10,
            retransmitTimeout: TimeSpan.FromSeconds(30),
            maxRetransmissions: 1
        );

        using UdpClient client = new(new IPEndPoint(IPAddress.Loopback, 0));
        await client.SendAsync(TftpTestClient.BuildReadRequest("file.bin"), ServerEndPoint());
        UdpReceiveResult first = await client.ReceiveAsync().WaitAsync(TimeSpan.FromSeconds(5));

        // An Error packet (opcode 5, code 0, message "no") to the transfer's own port.
        await client.SendAsync(
            new byte[] { 0x00, 0x05, 0x00, 0x00, (byte)'n', (byte)'o', 0x00 },
            first.RemoteEndPoint
        );
        await TftpTestClient.PollAsync(() => _server.ActiveTransferCount == 0);

        Assert.Empty(_logger.Warnings());
        await TriggerReportAsync();

        string warning = Assert.Single(_logger.Warnings());
        Assert.Contains("1 aborted by the client", warning);
    }

    /// <summary>
    ///     Shutdown flushes the outstanding socket failure count before the next reporting interval.
    /// </summary>
    [Fact]
    public async Task StopAsync_ReportsTheProblemsStillCounted()
    {
        await StartServerAsync(maxConcurrentTransfers: 50, maxTransfersPerClient: 10);
        _server.TransferSocketFactory = () =>
            throw new SocketException((int)SocketError.TooManyOpenSockets);

        using UdpClient client = new(new IPEndPoint(IPAddress.Loopback, 0));
        await client.SendAsync(TftpTestClient.BuildReadRequest("file.bin"), ServerEndPoint());
        // The count is 0 before the request is even received, so it proves nothing here. The
        // Debug entry is logged by the receive loop when it counts the failed socket, and the
        // loop stops reading once StopAsync cancels it, so only this entry shows that the
        // datagram was taken off the socket and counted.
        await TftpTestClient.PollAsync(() => _logger.Contains(LogLevel.Debug, "socket failure"));
        await TftpTestClient.PollAsync(() => _server.ActiveTransferCount == 0);

        // The interval has not passed, so only the forced report at the end of the loop logs.
        await _server.StopAsync(CancellationToken.None);

        string warning = Assert.Single(_logger.Warnings());
        Assert.Contains("1 transfer socket failures", warning);
    }

    /// <summary>
    ///     This method starts the server on an ephemeral port with the manual clock and a
    ///     one-minute report interval.
    /// </summary>
    private async Task StartServerAsync(
        int maxConcurrentTransfers,
        int maxTransfersPerClient,
        TimeSpan? retransmitTimeout = null,
        int maxRetransmissions = 1
    )
    {
        TftpServerOptions options = new()
        {
            Enable = true,
            Port = 0,
            RootDirectory = _rootDirectory,
            RetransmitTimeout = retransmitTimeout ?? TimeSpan.FromSeconds(30),
            MaxRetransmissions = maxRetransmissions,
            MaxConcurrentTransfers = maxConcurrentTransfers,
        };
        _server = new TftpServer(Options.Create(options), _logger)
        {
            MaxTransfersPerClient = maxTransfersPerClient,
            DropReportInterval = ReportInterval,
            TimeSource = _clock,
        };

        await _server.StartAsync(CancellationToken.None);
        Assert.True(_server.IsListening);
    }

    /// <summary>
    ///     This method moves the clock past the report interval and sends a datagram that is not
    ///     a request, which makes the receive loop run its reports, then waits until a Warning
    ///     appears.
    /// </summary>
    private async Task TriggerReportAsync()
    {
        _clock.Advance(ReportInterval + TimeSpan.FromSeconds(1));
        using UdpClient trigger = new(new IPEndPoint(IPAddress.Loopback, 0));
        await trigger.SendAsync(new byte[] { 0xFF }, ServerEndPoint());
        await TftpTestClient.PollAsync(() => _logger.Warnings().Count > 0);
    }

    /// <summary>
    ///     This method returns the problem summaries logged so far.
    /// </summary>
    private List<string> ProblemWarnings() =>
        [.. _logger.Warnings().Where(w => w.Contains("transfer problems"))];

    private IPEndPoint ServerEndPoint() => new(IPAddress.Loopback, _server.BoundPort);
}
