using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Protocol.Plain.Tests.Fakes;
using Ninlil.Dns.Server.Authoritative.Transfer;
using Ninlil.Dns.Server.Core.Events;
using Ninlil.Dns.Server.Core.Pipeline;
using Ninlil.Dns.Server.Core.RateLimiting;
using Ninlil.Dns.Server.Core.Resolution;

// Define our namespace.
namespace Ninlil.Dns.Protocol.Plain.Tests;

/// <summary>
///     This class starts a <see cref="TcpDnsListener" /> with a real
///     <see cref="DnsQueryProcessingPipeline" /> on a free loopback port, for the tests that
///     check how the listener behaves under pipelining, a stalled reader and a long zone
///     transfer. A query name decides what the fake resolver does: a name starting with
///     <c>slow</c> waits on <see cref="Gate" />, a name starting with <c>big</c> gets a reply of
///     about 56 000 octets, and anything else is answered at once. An optional fake
///     <see cref="IZoneTransferService" /> serves AXFR queries, and an optional
///     <see cref="IDnsRateLimiter" /> is given to the listener for them.
/// </summary>
internal sealed class TcpStreamTestHost : IAsyncDisposable
{
    private DnsQueryProcessingPipeline _pipeline;
    private TcpDnsListener _tcp;

    /// <summary>
    ///     Provides the TCP port assigned by the operating system for the test client.
    /// </summary>
    public int Port { get; private set; }

    /// <summary>
    ///     This property contains the gate the <c>slow</c> queries wait on; completing it lets
    ///     all of them answer.
    /// </summary>
    public TaskCompletionSource Gate { get; } =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>
    ///     This property contains how many <c>slow</c> queries are inside the resolver now.
    /// </summary>
    public int SlowInFlight => Volatile.Read(ref _slowInFlight);

    /// <summary>
    ///     This property contains the most <c>slow</c> queries the resolver ever held at once.
    /// </summary>
    public int MaxSlowInFlight => Volatile.Read(ref _maxSlowInFlight);

    private int _slowInFlight;
    private int _maxSlowInFlight;
    private readonly SemaphoreSlim _slowArrived = new(0);

    /// <summary>
    ///     This method starts the pipeline and a <see cref="TcpDnsListener" /> on port 0, so the
    ///     OS picks a free loopback port, and reads the port it chose from
    ///     <see cref="TcpDnsListener.BoundPort" />.
    /// </summary>
    public static async Task<TcpStreamTestHost> StartAsync(
        TimeSpan idleTimeout,
        IZoneTransferService transferService = null,
        IDnsRateLimiter rateLimiter = null
    )
    {
        TcpStreamTestHost host = new();

        host._pipeline = new DnsQueryProcessingPipeline(
            new DnsQueryDispatcher([new HostResolver(host)], new NoOpEventPublisher()),
            new StaticOptionsMonitor<DnsQueryProcessingPipelineOptions>(
                new DnsQueryProcessingPipelineOptions()
            ),
            NullLogger<DnsQueryProcessingPipeline>.Instance
        );
        await host._pipeline.StartAsync(CancellationToken.None);

        ServiceCollection services = new();

        if (transferService is not null)
            services.AddSingleton(transferService);

        host._tcp = new TcpDnsListener(
            host._pipeline,
            services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
            new StaticOptionsMonitor<PlainProtocolOptions>(
                new PlainProtocolOptions
                {
                    Port = 0,
                    ListenAddresses = "127.0.0.1",
                    TcpIdleTimeout = idleTimeout,
                }
            ),
            NullLogger<TcpDnsListener>.Instance,
            rateLimiter
        );
        await host._tcp.StartAsync(CancellationToken.None);

        // BackgroundService runs ExecuteAsync (which binds) as a continuation after StartAsync
        // returns; wait until the listener reports it is accepting or that the bind failed.
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(30));

        while (!host._tcp.IsListening && host._tcp.FailedListenAddresses.Count == 0)
        {
            Assert.False(
                deadline.IsCancellationRequested,
                "The listener did not report a bind outcome in time."
            );
            await Task.Delay(10);
        }

        if (!host._tcp.IsListening)
        {
            await host.DisposeAsync();
            throw new InvalidOperationException("The TCP listener could not bind a loopback port.");
        }

        host.Port = host._tcp.BoundPort;
        return host;
    }

    /// <summary>
    ///     This method waits until a <c>slow</c> query reaches the resolver.
    /// </summary>
    public Task WaitForSlowQueryAsync() => _slowArrived.WaitAsync(TimeSpan.FromSeconds(30));

    /// <summary>
    ///     Releases any gated work as it stops the listener and pipeline.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        Gate.TrySetResult();
        await _tcp.StopAsync(CancellationToken.None);
        await _pipeline.StopAsync(CancellationToken.None);
        await _pipeline.DisposeAsync();
    }

    /// <summary>
    ///     Bounds retries for tests with sub-second idle timeouts. The deadline starts when the
    ///     server accepts a connection, so a delayed client can miss it before sending its first
    ///     query. The tests retry only if the connection ends before its first reply. They assert
    ///     the rest of the exchange on the connection that delivers that reply.
    /// </summary>
    public const int MaxFreshConnectionAttempts = 4;

    /// <summary>
    ///     This method builds one length-prefixed query frame for a name and type.
    /// </summary>
    public static byte[] BuildFrame(
        ushort id,
        string name,
        DnsResourceRecordTypeEnum type = DnsResourceRecordTypeEnum.A
    )
    {
        byte[] message = DnsMessageWriter.Write(
            new DnsMessage
            {
                Id = id,
                Opcode = DnsOpcodeEnum.Query,
                RecursionDesired = true,
                Questions = { new DnsQuestion(DnsName.Parse(name), type, DnsClassEnum.Internet) },
            }
        );
        byte[] frame = new byte[2 + message.Length];
        BinaryPrimitives.WriteUInt16BigEndian(frame, (ushort)message.Length);
        message.CopyTo(frame, 2);
        return frame;
    }

    /// <summary>
    ///     This method reads one framed message, or returns <see langword="null" /> when the
    ///     server closed the connection (an orderly end or a reset).
    /// </summary>
    public static async Task<DnsMessage> ReadMessageOrEndAsync(NetworkStream stream)
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(30));
        byte[] prefix = new byte[2];

        try
        {
            await stream.ReadExactlyAsync(prefix, timeout.Token);
            byte[] message = new byte[BinaryPrimitives.ReadUInt16BigEndian(prefix)];
            await stream.ReadExactlyAsync(message, timeout.Token);
            return DnsMessageReader.Read(message, out _);
        }
        catch (Exception exception) when (exception is EndOfStreamException or IOException)
        {
            return null;
        }
    }

    /// <summary>
    ///     Implements the test resolver for short replies, gated queries, and replies large enough
    ///     to pressure the TCP writer.
    /// </summary>
    private sealed class HostResolver(TcpStreamTestHost host) : IDnsQueryResolver
    {
        /// <summary>
        ///     Echoes the request ID and question, with an optional gate or a large answer list
        ///     determined by the query name.
        /// </summary>
        public async ValueTask<DnsQueryResolution> TryResolveAsync(
            DnsQueryContext context,
            CancellationToken stoppingToken = default
        )
        {
            string name = context.Request.Questions[0].Name.ToString();
            DnsMessage response = new()
            {
                Id = context.Request.Id,
                IsResponse = true,
                Opcode = context.Request.Opcode,
                RecursionDesired = context.Request.RecursionDesired,
                ResponseCode = DnsResponseCodeEnum.NoError,
                Questions = { context.Request.Questions[0] },
            };

            if (name.StartsWith("slow", StringComparison.OrdinalIgnoreCase))
            {
                int now = Interlocked.Increment(ref host._slowInFlight);
                int max;

                do max = Volatile.Read(ref host._maxSlowInFlight);
                while (
                    now > max
                    && Interlocked.CompareExchange(ref host._maxSlowInFlight, now, max) != max
                );

                host._slowArrived.Release();

                try
                {
                    await host.Gate.Task.WaitAsync(stoppingToken);
                }
                finally
                {
                    Interlocked.Decrement(ref host._slowInFlight);
                }
            }
            else if (name.StartsWith("big", StringComparison.OrdinalIgnoreCase))
            {
                for (int index = 0; index < 3500; index++)
                    response.Answers.Add(
                        new DnsResourceRecord(
                            context.Request.Questions[0].Name,
                            DnsResourceRecordTypeEnum.A,
                            DnsClassEnum.Internet,
                            60,
                            [192, 0, 2, (byte)(index % 250)]
                        )
                    );
            }

            return DnsQueryResolution.Handled(response);
        }
    }

    /// <summary>
    ///     Keeps event publication out of TCP exchanges so timing assertions depend on socket and
    ///     resolver behavior.
    /// </summary>
    private sealed class NoOpEventPublisher : IDnsServerEventPublisher
    {
        /// <summary>
        ///     Discards events emitted by the test pipeline.
        /// </summary>
        public void Publish(IDnsServerEvent domainEvent) { }
    }
}
