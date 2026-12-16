using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Data.EngineHosts;
using Ninlil.Dns.Protocol.Plain;
using Ninlil.Dns.Server.RateLimiting;
using Ninlil.Dns.Server.Rewrites;
using Ninlil.Web.Models;
using Ninlil.Web.Valkey;

// Define our namespace.
namespace Ninlil.Web.Tests;

/// <summary>
///     Verifies that an admin write on one Ninlil host changes the DNS answers of a peer sharing
///     its SQLite database and Valkey server. The peers use independent caches and UDP sockets.
///     The two-second response deadline is shorter than the caches' 60-second backstop.
/// </summary>
[Collection(WebTestCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class ValkeyCacheInvalidationTests(NinlilDnsWebApplicationFactory factory)
{
    private const string InitialAddress = "192.0.2.10";
    private const string ChangedAddress = "192.0.2.20";

    /// <summary>Hosts without a usable namespace must never exchange cache notifications.</summary>
    [Fact]
    public async Task CacheInvalidation_WhenThePrefixIsBlank_DoesNotSubscribe()
    {
        await using SharedStorage storage = new(" ");
        await storage.Valkey.StartAsync();
        using WebApplicationFactory<Program> host = storage.StartHost(factory);
        Assert.Null(host.Services.GetService<ValkeyEntityChangeRelay>());
    }

    /// <summary>
    ///     A peer with a cached miss begins serving the new rewrite after the writer saves it.
    /// </summary>
    [Fact]
    public async Task Rewrite_WhenCreatedOnTheWriter_ReachesThePeer()
    {
        await using SharedStorage storage = new();
        await storage.Valkey.StartAsync();
        using WebApplicationFactory<Program> writer = storage.StartHost(factory);
        using WebApplicationFactory<Program> reader = storage.StartHost(factory);
        using HttpClient admin = await SignInAsync(writer);
        int port = await WaitForPeersAsync(writer, reader);

        string name = $"rewrite-{Guid.NewGuid():N}.test";
        DnsMessage before = await QueryAsync(port, name, TimeSpan.FromSeconds(5));
        Assert.NotNull(before);
        Assert.Equal(DnsResponseCodeEnum.Refused, before.ResponseCode);

        using HttpResponseMessage created = await admin.PostAsJsonAsync(
            "/api/dns-rewrites",
            new { domain = name, target = ChangedAddress }
        );
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        await AssertPeerAnswerAsync(port, name, ChangedAddress);
    }

    /// <summary>
    ///     A peer with a cached authoritative address serves the replacement record.
    /// </summary>
    [Fact]
    public async Task ZoneRecord_WhenReplacedOnTheWriter_ReachesThePeer()
    {
        await using SharedStorage storage = new();
        await storage.Valkey.StartAsync();
        using WebApplicationFactory<Program> writer = storage.StartHost(factory);
        using HttpClient admin = await SignInAsync(writer);

        string zone = $"invalidation-{Guid.NewGuid():N}.test";
        string name = $"www.{zone}";
        string records = await CreateZoneAsync(admin, zone);
        using HttpResponseMessage initial = await admin.PostAsJsonAsync(
            records,
            AddressRecord(name, InitialAddress)
        );
        Assert.Equal(HttpStatusCode.Created, initial.StatusCode);
        Guid record = (await initial.Content.ReadFromJsonAsync<RecordDetail>()).Id;

        using WebApplicationFactory<Program> reader = storage.StartHost(factory);
        int port = await WaitForPeersAsync(writer, reader);
        Assert.True(
            HasAddress(await QueryAsync(port, name, TimeSpan.FromSeconds(5)), InitialAddress),
            "The peer must answer from its cached zone before the record changes."
        );

        using HttpResponseMessage replaced = await admin.PutAsJsonAsync(
            $"{records}/{record}",
            AddressRecord(name, ChangedAddress)
        );
        Assert.Equal(HttpStatusCode.NoContent, replaced.StatusCode);

        await AssertPeerAnswerAsync(port, name, ChangedAddress);
    }

    /// <summary>
    ///     A new bypass rule lets a client query a peer with an exhausted rate-limit bucket.
    /// </summary>
    [Fact]
    public async Task AccessRule_WhenCreatedOnTheWriter_LetsThePeerAnswerTheRateLimitedClient()
    {
        await using SharedStorage storage = new();
        await storage.Valkey.StartAsync();
        using WebApplicationFactory<Program> writer = storage.StartHost(factory);
        using HttpClient admin = await SignInAsync(writer);

        string zone = $"access-{Guid.NewGuid():N}.test";
        string name = $"www.{zone}";
        string records = await CreateZoneAsync(admin, zone);
        using HttpResponseMessage initial = await admin.PostAsJsonAsync(
            records,
            AddressRecord(name, InitialAddress)
        );
        Assert.Equal(HttpStatusCode.Created, initial.StatusCode);

        using WebApplicationFactory<Program> reader = storage.StartHost(factory, rateLimit: true);
        int port = await WaitForPeersAsync(writer, reader);
        Assert.True(
            HasAddress(await QueryAsync(port, name, TimeSpan.FromSeconds(5)), InitialAddress)
        );

        // The first answer spends the only token. The bucket cannot refill during this test.
        Assert.Null(await QueryAsync(port, name, TimeSpan.FromMilliseconds(250)));

        using HttpResponseMessage created = await admin.PostAsJsonAsync(
            "/api/access-control-rules",
            new
            {
                name = $"bypass-{Guid.NewGuid():N}",
                cidr = $"{IPAddress.Loopback}/32",
                capabilities = new[] { "RateLimitBypass" },
            }
        );
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        await AssertPeerAnswerAsync(port, name, InitialAddress);
    }

    private static async Task<HttpClient> SignInAsync(WebApplicationFactory<Program> host)
    {
        HttpClient client = host.CreateClient();
        try
        {
            using HttpResponseMessage response = await client.PostAsJsonAsync(
                "/api/auth/login",
                new LoginRequest(
                    NinlilDnsWebApplicationFactory.AdminUserName,
                    NinlilDnsWebApplicationFactory.AdminPassword
                )
            );
            response.EnsureSuccessStatusCode();
            LoginResponse login = await response.Content.ReadFromJsonAsync<LoginResponse>();
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
                "Bearer",
                login.AccessToken
            );

            return client;
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    private static async Task<string> CreateZoneAsync(HttpClient admin, string zone)
    {
        using HttpResponseMessage created = await admin.PostAsJsonAsync(
            "/api/zones",
            new { name = zone, type = "Primary" }
        );
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Guid id = (await created.Content.ReadFromJsonAsync<ZoneDetail>()).Id;

        string records = $"/api/zones/{id}/records";
        using HttpResponseMessage soa = await admin.PostAsJsonAsync(
            records,
            new
            {
                name = zone,
                type = "SOA",
                timeToLiveSeconds = 3600,
                data = new
                {
                    primaryNameServer = $"ns1.{zone}",
                    responsiblePersonMailbox = $"admin.{zone}",
                    serial = 1,
                    refreshSeconds = 3600,
                    retrySeconds = 600,
                    expireSeconds = 604800,
                    minimumTtlSeconds = 300,
                },
            }
        );
        Assert.Equal(HttpStatusCode.Created, soa.StatusCode);

        return records;
    }

    private static object AddressRecord(string name, string address) =>
        new
        {
            name,
            type = "A",
            timeToLiveSeconds = 300,
            data = new { address },
        };

    private static async Task<int> WaitForPeersAsync(
        WebApplicationFactory<Program> writer,
        WebApplicationFactory<Program> reader
    )
    {
        ValkeyEntityChangeRelay send =
            writer.Services.GetRequiredService<ValkeyEntityChangeRelay>();
        ValkeyEntityChangeRelay receive =
            reader.Services.GetRequiredService<ValkeyEntityChangeRelay>();
        UdpDnsListener udp = reader
            .Services.GetServices<IHostedService>()
            .OfType<UdpDnsListener>()
            .Single();

        using CancellationTokenSource ready = new(TimeSpan.FromSeconds(15));
        try
        {
            while (!send.IsSubscribed || !receive.IsSubscribed || udp.BoundPort == 0)
                await Task.Delay(TimeSpan.FromMilliseconds(25), ready.Token);
        }
        catch (OperationCanceledException) when (ready.IsCancellationRequested)
        {
            Assert.Fail(
                "The writer and reader must subscribe on Valkey and bind the reader's UDP port."
            );
        }

        return udp.BoundPort;
    }

    private static async Task AssertPeerAnswerAsync(int port, string name, string address)
    {
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(2));
        try
        {
            while (true)
            {
                DnsMessage reply = await QueryAsync(
                    port,
                    name,
                    TimeSpan.FromMilliseconds(150),
                    deadline.Token
                );
                if (HasAddress(reply, address))
                    return;

                await Task.Delay(TimeSpan.FromMilliseconds(25), deadline.Token);
            }
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested)
        {
            Assert.Fail(
                $"The peer did not answer {name} with {address} within two seconds of the write."
            );
        }
    }

    private static bool HasAddress(DnsMessage reply, string address) =>
        reply is { ResponseCode: DnsResponseCodeEnum.NoError }
        && reply.Answers.Any(record =>
            record.Type == DnsResourceRecordTypeEnum.A
            && record.Data.SequenceEqual(IPAddress.Parse(address).GetAddressBytes())
        );

    private static async Task<DnsMessage> QueryAsync(
        int port,
        string name,
        TimeSpan receiveTimeout,
        CancellationToken stoppingToken = default
    )
    {
        DnsMessage query = new()
        {
            Id = (ushort)Random.Shared.Next(1, ushort.MaxValue),
            Opcode = DnsOpcodeEnum.Query,
            Questions =
            {
                new DnsQuestion(
                    DnsName.Parse(name),
                    DnsResourceRecordTypeEnum.A,
                    DnsClassEnum.Internet
                ),
            },
        };

        using UdpClient client = new(new IPEndPoint(IPAddress.Loopback, 0));
        client.Connect(IPAddress.Loopback, port);
        await client.SendAsync(DnsMessageWriter.Write(query), stoppingToken);

        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(
            stoppingToken
        );
        timeout.CancelAfter(receiveTimeout);
        try
        {
            UdpReceiveResult result = await client.ReceiveAsync(timeout.Token);
            DnsMessage reply = DnsMessageReader.Read(result.Buffer);
            Assert.Equal(query.Id, reply.Id);
            return reply;
        }
        catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
        {
            return null;
        }
    }

    /// <summary>
    ///     Owns an isolated Valkey server and SQLite file shared by a single test's two hosts.
    ///     The hosts must be disposed before the test deletes their settings and database files.
    /// </summary>
    private sealed class SharedStorage(string keyPrefix = null) : IAsyncDisposable
    {
        private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory(
            "ninlil-valkey-web-"
        );
        private readonly string prefix = keyPrefix ?? $"test-{Guid.NewGuid():N}";

        /// <summary>The Valkey server both hosts connect to.</summary>
        public ValkeyHost Valkey { get; } = new();

        /// <summary>Builds one peer with the common store and independent listener ports.</summary>
        public WebApplicationFactory<Program> StartHost(
            NinlilDnsWebApplicationFactory factory,
            bool rateLimit = false
        )
        {
            Dictionary<string, string> variables = new()
            {
                ["NINLIL_STORAGE_CONNECTION_STRING"] =
                    $"Data Source={Path.Combine(directory.FullName, "ninlil.sqlite3")};Pooling=False",
                ["NINLIL_DNS_SERVER_RUNTIME_SETTINGS_CONFIGURATION_FILE_PATH"] = Path.Combine(
                    directory.FullName,
                    "settings.json"
                ),
                ["NINLIL_VALKEY_CONNECTION_STRING"] = Valkey.ConnectionString,
                ["NINLIL_VALKEY_KEY_PREFIX"] = prefix,
                ["NINLIL_VALKEY_ENABLE_CACHE_INVALIDATION"] = "true",
            };
            Dictionary<string, string> previous = variables.Keys.ToDictionary(
                key => key,
                Environment.GetEnvironmentVariable
            );

            try
            {
                // Program makes its storage and Valkey registration decisions before the test
                // service callbacks run. The shared test collection serializes these assignments.
                foreach ((string key, string value) in variables)
                    Environment.SetEnvironmentVariable(key, value);

                return factory.CreateSecondHost(builder =>
                    builder.ConfigureTestServices(services =>
                    {
                        services.PostConfigure<DnsRewriteOptions>(options => options.Enable = true);
                        services.PostConfigure<DnsRateLimitOptions>(options =>
                        {
                            options.Enable = rateLimit;
                            options.BurstSize = 1;
                            options.QueriesPerSecond = 0.01;
                        });
                    })
                );
            }
            finally
            {
                foreach ((string key, string value) in previous)
                    Environment.SetEnvironmentVariable(key, value);
            }
        }

        /// <inheritdoc />
        public async ValueTask DisposeAsync()
        {
            try
            {
                await Valkey.DisposeAsync();
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }
    }
}
