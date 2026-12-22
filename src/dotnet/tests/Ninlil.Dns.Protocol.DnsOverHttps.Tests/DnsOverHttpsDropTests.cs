using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Protocol.DnsOverHttps.Tests.Fakes;
using Ninlil.Dns.Server.Core.Events;
using Ninlil.Dns.Server.Core.Filtering;
using Ninlil.Dns.Server.Core.Pipeline;
using Ninlil.Dns.Server.Core.RateLimiting;
using Ninlil.Dns.Server.Core.Resolution;

// Define our namespace.
namespace Ninlil.Dns.Protocol.DnsOverHttps.Tests;

/// <summary>
///     This class tests how <see cref="DnsOverHttpsHostedService" /> answers a query that
///     <see cref="DnsQueryProcessingPipeline" /> drops: 429 when rate limited, 400 for a
///     malformed message, 500 for an internal failure, and an aborted connection for a denied
///     client. It runs a real Kestrel server over HTTPS on a free loopback port, with a fake
///     limiter, filter engine or resolver in the pipeline. After a throwaway warm-up request,
///     the timed request must finish within a second, which proves the handler no longer waits for a reply that never comes.
/// </summary>
public sealed class DnsOverHttpsDropTests
{
    /// <summary>
    ///     Denies individual requests to exercise the HTTP response for a rate-limited query.
    /// </summary>
    private sealed class DenyLimiter : IDnsRateLimiter
    {
        /// <summary>Denies the per-client rate check on every call.</summary>
        public ValueTask<bool> TryAcquireAsync(
            IPAddress remoteAddress,
            CancellationToken stoppingToken = default
        ) => ValueTask.FromResult(false);

        /// <summary>
        ///     Allows subnet traffic so the per-client limit determines the outcome.
        /// </summary>
        public ValueTask<DnsSubnetRateLimitDecisionEnum> CheckSubnetLimitAsync(
            IPAddress remoteAddress,
            bool isUdp,
            CancellationToken stoppingToken = default
        ) => ValueTask.FromResult(DnsSubnetRateLimitDecisionEnum.Allow);
    }

    /// <summary>
    ///     Denies the client before domain resolution to exercise the HTTP connection abort path.
    /// </summary>
    private sealed class DenyClientFilterEngine : IDnsFilterEngine
    {
        /// <inheritdoc />
        public ValueTask<DnsDomainExplanation> ExplainDomainAsync(
            DnsName name,
            IPAddress client,
            string clientId,
            bool allLists,
            CancellationToken stoppingToken = default
        ) => throw new NotSupportedException();

        /// <summary>Denies any client at the initial pipeline filter check.</summary>
        public ValueTask<DnsFilterDecision> EvaluateClientAsync(
            IPAddress remoteAddress,
            CancellationToken stoppingToken = default,
            string clientId = null
        ) => ValueTask.FromResult(DnsFilterDecision.Denied("test denial"));

        /// <summary>
        ///     Allows any question name so domain filtering introduces no second denial.
        /// </summary>
        public ValueTask<DnsFilterDecision> EvaluateDomainAsync(
            DnsName queriedName,
            IPAddress remoteAddress,
            CancellationToken stoppingToken = default,
            string clientId = null
        ) => ValueTask.FromResult(DnsFilterDecision.Allowed);

        /// <summary>
        ///     Allows any response so response filtering introduces no second denial.
        /// </summary>
        public ValueTask<DnsFilterDecision> EvaluateResponseAsync(
            DnsMessage response,
            IPAddress remoteAddress,
            CancellationToken stoppingToken = default,
            string clientId = null
        ) => ValueTask.FromResult(DnsFilterDecision.Allowed);

        /// <summary>
        ///     Returns the request unchanged as a placeholder for the unused synthetic-answer path.
        /// </summary>
        public DnsMessage BuildDeniedResponse(DnsMessage request) => request;
    }

    /// <summary>Fails during resolution to exercise the HTTP server error path.</summary>
    private sealed class ThrowingResolver : IDnsQueryResolver
    {
        /// <summary>
        ///     Throws an InvalidOperationException for each query that reaches the resolver.
        /// </summary>
        public ValueTask<DnsQueryResolution> TryResolveAsync(
            DnsQueryContext context,
            CancellationToken stoppingToken = default
        ) => throw new InvalidOperationException("resolver failure");
    }

    /// <summary>
    ///     Discards pipeline events so the tests can focus on HTTP outcomes and deadlines.
    /// </summary>
    private sealed class NoOpEventPublisher : IDnsServerEventPublisher
    {
        /// <summary>Ignores the supplied event.</summary>
        public void Publish(IDnsServerEvent domainEvent) { }
    }

    private static byte[] BuildQueryBytes() =>
        DnsMessageWriter.Write(
            new DnsMessage
            {
                Id = 7,
                RecursionDesired = true,
                Questions =
                {
                    new DnsQuestion(
                        DnsName.Parse("drop.example."),
                        DnsResourceRecordTypeEnum.A,
                        DnsClassEnum.Internet
                    ),
                },
            }
        );

    /// <summary>
    ///     This method starts the pipeline and the DoH server, posts the given body, and returns
    ///     the status code, or <see langword="null" /> when the connection was aborted. It also
    ///     returns how long the request took.
    /// </summary>
    private static async Task<(HttpStatusCode? Status, TimeSpan Elapsed)> PostAsync(
        byte[] body,
        IDnsRateLimiter rateLimiter = null,
        IDnsFilterEngine filterEngine = null,
        IDnsQueryResolver resolver = null
    )
    {
        DnsQueryProcessingPipeline pipeline = new(
            new DnsQueryDispatcher([resolver ?? new ThrowingResolver()], new NoOpEventPublisher()),
            new StaticOptionsMonitor<DnsQueryProcessingPipelineOptions>(
                new DnsQueryProcessingPipelineOptions { WorkerCount = 1 }
            ),
            NullLogger<DnsQueryProcessingPipeline>.Instance,
            filterEngine,
            rateLimiter
        );
        await pipeline.StartAsync(CancellationToken.None);

        DnsOverHttpsHostedService service = new(
            pipeline,
            Options.Create(new DnsOverHttpsOptions { Enable = true }),
            Options.Create(new DnsOverHttpsListenerOptions { Port = 0 }),
            NullLogger<DnsOverHttpsHostedService>.Instance
        );

        try
        {
            await service.StartAsync(CancellationToken.None);

            using HttpClient client = new(
                new HttpClientHandler
                {
                    ServerCertificateCustomValidationCallback = (_, _, _, _) => true,
                }
            )
            {
                BaseAddress = new Uri($"https://127.0.0.1:{service.BoundPort}/dns-query"),
                Timeout = TimeSpan.FromSeconds(10),
            };

            // The first request pays for the TLS handshake and the first use of the server's
            // code paths, which is not what the one-second bound is about: it guards against a
            // handler that waits for a reply that never comes, and such a wait lasts far longer
            // than one second. A throwaway request first lets the timed one measure only the
            // handler. The outcome is ignored; a denied client aborts this connection, so the
            // timed request then pays for a new handshake, but the server is warm by then.
            try
            {
                using ByteArrayContent warmUpContent = NewContent(body);
                using HttpResponseMessage warmUpResponse = await client.PostAsync(
                    "",
                    warmUpContent
                );
            }
            catch (HttpRequestException)
            {
                // Expected when the pipeline drops the connection.
            }

            using ByteArrayContent content = NewContent(body);

            Stopwatch stopwatch = Stopwatch.StartNew();
            try
            {
                using HttpResponseMessage response = await client.PostAsync("", content);
                return (response.StatusCode, stopwatch.Elapsed);
            }
            catch (HttpRequestException)
            {
                return (null, stopwatch.Elapsed);
            }
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            await pipeline.StopAsync(CancellationToken.None);
            await pipeline.DisposeAsync();
        }
    }

    private static ByteArrayContent NewContent(byte[] body)
    {
        ByteArrayContent content = new(body);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/dns-message");

        return content;
    }

    /// <summary>A per-client limit returns HTTP 429 within the response deadline.</summary>
    [Fact]
    public async Task ARateLimitedQueryGets429Promptly()
    {
        (HttpStatusCode? status, TimeSpan elapsed) = await PostAsync(
            BuildQueryBytes(),
            rateLimiter: new DenyLimiter()
        );

        Assert.Equal(HttpStatusCode.TooManyRequests, status);
        Assert.True(elapsed < TimeSpan.FromSeconds(1), $"took {elapsed}");
    }

    /// <summary>An undecodable DNS body returns HTTP 400 within the response deadline.</summary>
    [Fact]
    public async Task AMalformedMessageGets400Promptly()
    {
        (HttpStatusCode? status, TimeSpan elapsed) = await PostAsync([1, 2, 3]);

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.True(elapsed < TimeSpan.FromSeconds(1), $"took {elapsed}");
    }

    /// <summary>
    ///     An explicitly denied client sees the connection close without an HTTP response.
    /// </summary>
    [Fact]
    public async Task ADeniedClientConnectionIsAbortedWithNoResponsePromptly()
    {
        (HttpStatusCode? status, TimeSpan elapsed) = await PostAsync(
            BuildQueryBytes(),
            filterEngine: new DenyClientFilterEngine()
        );

        Assert.Null(status);
        Assert.True(elapsed < TimeSpan.FromSeconds(1), $"took {elapsed}");
    }

    /// <summary>A resolver exception returns HTTP 500 within the response deadline.</summary>
    [Fact]
    public async Task AnInternalFailureGets500Promptly()
    {
        (HttpStatusCode? status, TimeSpan elapsed) = await PostAsync(BuildQueryBytes());

        Assert.Equal(HttpStatusCode.InternalServerError, status);
        Assert.True(elapsed < TimeSpan.FromSeconds(1), $"took {elapsed}");
    }
}
