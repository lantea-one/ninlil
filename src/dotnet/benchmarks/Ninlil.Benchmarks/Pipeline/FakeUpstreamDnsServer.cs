using System.Net;
using System.Net.Sockets;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Common.Wire.Records;

// Define our namespace.
namespace Ninlil.Benchmarks.Pipeline;

/// <summary>
///     Serves synthetic DNS replies over UDP for in-process and standalone benchmarks.
///     A queries get a fixed address and other query types get an empty answer with NOERROR.
///     An optional delay simulates a slower upstream. Benchmarks use <see cref="ReceivedCount" />
///     to check which queries reach the upstream.
/// </summary>
public sealed class FakeUpstreamDnsServer : IAsyncDisposable
{
    /// <summary>
    ///     This constant contains the TTL of the answers; it is long enough that a cached answer
    ///     stays fresh for a whole run.
    /// </summary>
    public const uint AnswerTimeToLiveSeconds = 300;

    /// <summary>
    ///     This constant contains the address every answer carries.
    /// </summary>
    public static readonly IPAddress AnswerAddress = IPAddress.Parse("192.0.2.77");

    private readonly Socket _socket;
    private readonly CancellationTokenSource _stopping = new();
    private readonly Task _loop;
    private readonly TimeSpan _delay;
    private long _received;

    /// <summary>
    ///     Starts the upstream on IPv4 loopback with an OS-assigned port.
    /// </summary>
    /// <param name="delay">How long the server waits before it answers each query.</param>
    public FakeUpstreamDnsServer(TimeSpan delay = default)
        : this(new IPEndPoint(IPAddress.Loopback, 0), delay) { }

    /// <summary>
    ///     Starts the upstream at a benchmark's chosen address and port.
    /// </summary>
    /// <param name="listenEndpoint">A local IPv4 or IPv6 endpoint. Port zero lets the OS choose.</param>
    /// <param name="delay">How long the server waits before it answers each query.</param>
    public FakeUpstreamDnsServer(IPEndPoint listenEndpoint, TimeSpan delay = default)
    {
        _delay = delay;
        _socket = new Socket(listenEndpoint.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
        try
        {
            _socket.Bind(listenEndpoint);
        }
        catch
        {
            _socket.Dispose();
            _stopping.Dispose();
            throw;
        }
        Port = ((IPEndPoint)_socket.LocalEndPoint).Port;
        _loop = Task.Run(() => ReceiveLoopAsync(_stopping.Token));
    }

    /// <summary>
    ///     This property contains the UDP port the server listens on.
    /// </summary>
    public int Port { get; }

    /// <summary>
    ///     The cumulative number of UDP datagrams received.
    /// </summary>
    public long ReceivedCount => Interlocked.Read(ref _received);

    private async Task ReceiveLoopAsync(CancellationToken stoppingToken)
    {
        byte[] buffer = new byte[4096];
        EndPoint any = new IPEndPoint(
            _socket.AddressFamily == AddressFamily.InterNetworkV6
                ? IPAddress.IPv6Any
                : IPAddress.Any,
            0
        );

        while (!stoppingToken.IsCancellationRequested)
        {
            SocketReceiveFromResult result;

            try
            {
                result = await _socket.ReceiveFromAsync(buffer, any, stoppingToken);
            }
            catch (Exception exception)
                when (exception is OperationCanceledException or ObjectDisposedException)
            {
                break;
            }
            catch (SocketException)
            {
                // An ICMP error for an earlier reply must not stop the server.
                continue;
            }

            Interlocked.Increment(ref _received);
            byte[] query = buffer[..result.ReceivedBytes];
            EndPoint sender = result.RemoteEndPoint;

            // Each answer runs on its own task so a delay does not serialize the queries.
            _ = Task.Run(() => AnswerAsync(query, sender, stoppingToken), stoppingToken);
        }
    }

    private async Task AnswerAsync(byte[] query, EndPoint sender, CancellationToken stoppingToken)
    {
        try
        {
            DnsMessage request = DnsMessageReader.Read(query);

            if (request.IsResponse || request.Questions.Count == 0)
                return;

            DnsQuestion question = request.Questions[0];

            DnsMessage response = new()
            {
                Id = request.Id,
                IsResponse = true,
                Opcode = request.Opcode,
                RecursionDesired = request.RecursionDesired,
                RecursionAvailable = true,
                ResponseCode = DnsResponseCodeEnum.NoError,
                Questions = { question },
            };
            if (question.Type == DnsResourceRecordTypeEnum.A)
                response.Answers.Add(
                    new DnsResourceRecord(
                        question.Name,
                        DnsResourceRecordTypeEnum.A,
                        DnsClassEnum.Internet,
                        AnswerTimeToLiveSeconds,
                        new ARecordDataCodec().Write(new ARecordData(AnswerAddress))
                    )
                );

            if (_delay > TimeSpan.Zero)
                await Task.Delay(_delay, stoppingToken);

            await _socket.SendToAsync(DnsMessageWriter.Write(response), sender, stoppingToken);
        }
        catch (Exception exception)
            when (exception is OperationCanceledException or ObjectDisposedException)
        {
            // The server is stopping.
        }
        catch (Exception exception) when (exception is SocketException or FormatException)
        {
            // A malformed query or a vanished client gets no answer.
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await _stopping.CancelAsync();
        _socket.Dispose();
        await _loop;
        _stopping.Dispose();
    }
}
