using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Common.Wire.Records;
using Ninlil.Web.Models;

// Define our namespace.
namespace Ninlil.Web.Tests;

/// <summary>
///     Exercises the DNS lookup route on the shared web host with a bound loopback upstream.
///     The fixture reports the questions it receives and replies with deterministic records.
/// </summary>
[Collection(WebTestCollection.Name)]
public sealed class DnsLookupTests(NinlilDnsWebApplicationFactory factory)
{
    private const string Route = "/api/dns-lookup";
    private const string Permission = "dnslookup:manage";
    private const string QueryName = "host.example.test.";
    private static readonly DnsName ZoneName = DnsName.Parse("example.test.");
    private static readonly DnsName NameServer = DnsName.Parse("ns.example.test.");

    /// <summary>Authentication and the lookup permission are required before sending a packet.</summary>
    [Theory]
    [InlineData(null, HttpStatusCode.Unauthorized)]
    [InlineData("querylog:read", HttpStatusCode.Forbidden)]
    public async Task Lookup_WithoutLookupPermission_DoesNotContactUpstream(
        string permission,
        HttpStatusCode expectedStatus
    )
    {
        using UdpClient upstream = new(new IPEndPoint(IPAddress.Loopback, 0));
        using HttpClient client = permission is null
            ? factory.CreateClient()
            : await CreateReaderAsync(permission);
        using HttpResponseMessage response = await client.PostAsJsonAsync(
            Route,
            new
            {
                name = QueryName,
                type = "A",
                server = Endpoint(upstream).ToString(),
                transport = "Udp",
            }
        );
        Assert.Equal(expectedStatus, response.StatusCode);
        Assert.Equal(0, upstream.Available);
    }

    /// <summary>Invalid inputs fail before a question goes to the nominated loopback address.</summary>
    [Theory]
    [InlineData(" ", "A", "Udp")]
    [InlineData("host..example.test.", "A", "Udp")]
    [InlineData(QueryName, "XYZ", "Udp")]
    [InlineData(QueryName, "AXFR", "Tcp")]
    [InlineData(QueryName, "A", "Unknown")]
    [InlineData(QueryName, "A", "Https")]
    [InlineData(QueryName, "A", "DnsCrypt")]
    public async Task Lookup_InvalidInput_ReturnsBadRequest(
        string name,
        string type,
        string transport
    )
    {
        using UdpClient upstream = new(new IPEndPoint(IPAddress.Loopback, 0));
        using HttpClient client = await SignInAsAdministratorAsync();
        using HttpResponseMessage response = await client.PostAsJsonAsync(
            Route,
            new
            {
                name,
                type,
                server = Endpoint(upstream).ToString(),
                transport,
            }
        );
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, upstream.Available);
    }

    /// <summary>The permission catalog exposes the grant used by the console and API.</summary>
    [Fact]
    public async Task ListPermissions_AsAdministrator_OffersDnsLookupGrant()
    {
        using HttpClient admin = await SignInAsAdministratorAsync();
        string[] permissions = await admin.GetFromJsonAsync<string[]>("/api/permissions");
        Assert.Contains(Permission, permissions);
    }

    /// <summary>A grant without wildcard access can inspect all three DNS response sections.</summary>
    [Fact]
    public async Task Lookup_AsGrantedReader_ReturnsAnswerAuthorityAndAdditionalRecords()
    {
        using HttpClient client = await CreateReaderAsync(Permission);
        (JsonElement result, DnsMessage query, int port) = await ExchangeAsync(
            client,
            QueryName,
            q => new DnsMessage
            {
                IsAuthoritativeAnswer = true,
                RecursionAvailable = true,
                AuthenticData = true,
                Answers = [Address(q.Name, "192.0.2.4", 600)],
                AuthorityRecords =
                [
                    new DnsResourceRecord(
                        ZoneName,
                        DnsResourceRecordTypeEnum.NS,
                        DnsClassEnum.Internet,
                        900,
                        DnsRecordDataCodecRegistry.Encode(
                            DnsResourceRecordTypeEnum.NS,
                            new NsRecordData(NameServer)
                        )
                    ),
                ],
                AdditionalRecords = [Address(NameServer, "192.0.2.5", 900)],
            }
        );

        Assert.Equal(QueryName, result.GetProperty("name").GetString());
        Assert.Equal("A", result.GetProperty("type").GetString());
        Assert.Equal("Udp", result.GetProperty("transport").GetString());
        Assert.Equal("127.0.0.1", result.GetProperty("serverAddress").GetString());
        Assert.Equal(port, result.GetProperty("port").GetInt32());
        Assert.True(result.GetProperty("elapsedMilliseconds").GetDouble() >= 0);
        Assert.Equal("NOERROR", result.GetProperty("responseCode").GetString());
        Assert.True(result.GetProperty("authoritative").GetBoolean());
        Assert.True(result.GetProperty("recursionAvailable").GetBoolean());
        Assert.True(result.GetProperty("authenticData").GetBoolean());
        Assert.False(result.GetProperty("truncated").GetBoolean());

        DnsQuestion question = Assert.Single(query.Questions);
        Assert.Equal(DnsName.Parse(QueryName), question.Name);
        Assert.Equal(DnsResourceRecordTypeEnum.A, question.Type);
        Assert.Equal(DnsClassEnum.Internet, question.Class);
        Assert.Equal(DnsOpcodeEnum.Query, query.Opcode);
        Assert.False(query.IsResponse);
        Assert.True(query.RecursionDesired);
        AssertRecord(result, "answers", QueryName, "A", 600, "192.0.2.4");
        AssertRecord(result, "authority", "example.test.", "NS", 900, "ns.example.test.");
        AssertRecord(result, "additional", "ns.example.test.", "A", 900, "192.0.2.5");
    }

    /// <summary>The lookup reports NXDOMAIN as a DNS reply with its negative-cache SOA.</summary>
    [Fact]
    public async Task Lookup_WhenNameDoesNotExist_ReturnsNxDomainAndSoa()
    {
        using HttpClient client = await SignInAsAdministratorAsync();
        (JsonElement result, _, _) = await ExchangeAsync(
            client,
            "absent.example.test.",
            _ => new DnsMessage
            {
                ResponseCode = DnsResponseCodeEnum.NxDomain,
                AuthorityRecords =
                [
                    new DnsResourceRecord(
                        ZoneName,
                        DnsResourceRecordTypeEnum.Soa,
                        DnsClassEnum.Internet,
                        300,
                        DnsRecordDataCodecRegistry.Encode(
                            DnsResourceRecordTypeEnum.Soa,
                            new SoaRecordData(
                                NameServer,
                                DnsName.Parse("hostmaster.example.test."),
                                7,
                                3600,
                                900,
                                86400,
                                300
                            )
                        )
                    ),
                ],
            }
        );

        Assert.Equal("NXDOMAIN", result.GetProperty("responseCode").GetString());
        Assert.Empty(result.GetProperty("answers").EnumerateArray());
        AssertRecord(
            result,
            "authority",
            "example.test.",
            "SOA",
            300,
            "ns.example.test. hostmaster.example.test. 7 3600 900 86400 300"
        );
        Assert.Empty(result.GetProperty("additional").EnumerateArray());
    }

    private static void AssertRecord(
        JsonElement result,
        string section,
        string name,
        string type,
        int ttl,
        string data
    )
    {
        JsonElement record = Assert.Single(result.GetProperty(section).EnumerateArray());
        Assert.Equal(name, record.GetProperty("name").GetString());
        Assert.Equal(type, record.GetProperty("type").GetString());
        Assert.Equal("IN", record.GetProperty("recordClass").GetString());
        Assert.Equal(ttl, record.GetProperty("ttl").GetInt32());
        Assert.Equal(data, record.GetProperty("data").GetString());
    }

    /// <summary>The API requires an explicit transport even though UDP has enum value zero.</summary>
    [Fact]
    public async Task Lookup_MissingTransport_RejectsBeforeDispatch()
    {
        using UdpClient upstream = new(new IPEndPoint(IPAddress.Loopback, 0));
        using HttpClient client = await SignInAsAdministratorAsync();
        using HttpResponseMessage response = await client.PostAsJsonAsync(
            Route,
            new
            {
                name = QueryName,
                type = "A",
                server = Endpoint(upstream).ToString(),
            }
        );
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, upstream.Available);
    }

    /// <summary>
    ///     A silent loopback server holds all permits. The next request must fail immediately,
    ///     and the admitted lookups time out without triggering another datagram.
    /// </summary>
    [Fact]
    public async Task Lookup_EightPendingQuestions_RefusesExcessWorkAndTimesOut()
    {
        using UdpClient upstream = new(new IPEndPoint(IPAddress.Loopback, 0));
        using HttpClient client = await SignInAsAdministratorAsync();
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(30));
        var request = new
        {
            name = QueryName,
            type = "A",
            transport = "Udp",
            server = Endpoint(upstream).ToString(),
        };
        Task<HttpResponseMessage>[] pending =
        [
            .. Enumerable
                .Range(0, 8)
                .Select(_ => client.PostAsJsonAsync(Route, request, deadline.Token)),
        ];
        try
        {
            foreach (var _ in pending)
                await upstream.ReceiveAsync(deadline.Token);
            using HttpResponseMessage excess = await client.PostAsJsonAsync(
                Route,
                request,
                deadline.Token
            );
            Assert.Equal(HttpStatusCode.TooManyRequests, excess.StatusCode);
            foreach (HttpResponseMessage response in await Task.WhenAll(pending))
                Assert.Equal(HttpStatusCode.GatewayTimeout, response.StatusCode);
            Assert.Equal(0, upstream.Available);
        }
        finally
        {
            await deadline.CancelAsync();
            foreach (var task in pending)
            {
                try
                {
                    (await task).Dispose();
                }
                catch (OperationCanceledException) when (deadline.IsCancellationRequested) { }
            }
        }
    }

    private static IPEndPoint Endpoint(UdpClient upstream) =>
        (IPEndPoint)upstream.Client.LocalEndPoint;

    private static DnsResourceRecord Address(DnsName name, string address, uint ttl) =>
        new(
            name,
            DnsResourceRecordTypeEnum.A,
            DnsClassEnum.Internet,
            ttl,
            IPAddress.Parse(address).GetAddressBytes()
        );

    private static async Task<(JsonElement Result, DnsMessage Query, int Port)> ExchangeAsync(
        HttpClient client,
        string name,
        Func<DnsQuestion, DnsMessage> buildReply
    )
    {
        using UdpClient upstream = new(new IPEndPoint(IPAddress.Loopback, 0));
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(15));
        CancellationToken stoppingToken = deadline.Token;
        int port = Endpoint(upstream).Port;
        Task<DnsMessage> exchange = ReplyOnceAsync(upstream, buildReply, stoppingToken);
        try
        {
            using HttpResponseMessage response = await client.PostAsJsonAsync(
                Route,
                new
                {
                    name,
                    type = "A",
                    server = Endpoint(upstream).ToString(),
                    transport = "Udp",
                },
                stoppingToken
            );
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            JsonElement result = await response.Content.ReadFromJsonAsync<JsonElement>(
                stoppingToken
            );
            return (result, await exchange, port);
        }
        finally
        {
            // When the route rejects the request, the responder has no packet to read.
            await deadline.CancelAsync();
            try
            {
                await exchange;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        }
    }

    private static async Task<DnsMessage> ReplyOnceAsync(
        UdpClient upstream,
        Func<DnsQuestion, DnsMessage> buildReply,
        CancellationToken stoppingToken
    )
    {
        UdpReceiveResult packet = await upstream.ReceiveAsync(stoppingToken);
        DnsMessage query = DnsMessageReader.Read(packet.Buffer);
        DnsMessage reply = buildReply(Assert.Single(query.Questions));
        reply.Id = query.Id;
        reply.IsResponse = true;
        reply.RecursionDesired = query.RecursionDesired;
        reply.Questions.AddRange(query.Questions);
        await upstream.SendAsync(
            DnsMessageWriter.Write(reply),
            packet.RemoteEndPoint,
            stoppingToken
        );
        return query;
    }

    private async Task<HttpClient> CreateReaderAsync(string permission)
    {
        using HttpClient admin = await SignInAsAdministratorAsync();
        string userName = $"dns-lookup-{Guid.NewGuid():N}";
        const string password = "Lookup-Grant-Password-1234!";
        using HttpResponseMessage create = await admin.PostAsJsonAsync(
            "/api/users",
            new CreateUserRequest(userName, password, $"{userName}@localhost.local", "DNS Lookup")
        );
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        UserSummary user = await create.Content.ReadFromJsonAsync<UserSummary>();

        using HttpResponseMessage grant = await admin.PostAsJsonAsync(
            $"/api/users/{user.Id}/permissions",
            new UserPermissionRequest(permission)
        );
        Assert.Equal(HttpStatusCode.NoContent, grant.StatusCode);
        return await SignInAsync(userName, password);
    }

    private Task<HttpClient> SignInAsAdministratorAsync() =>
        SignInAsync(
            NinlilDnsWebApplicationFactory.AdminUserName,
            NinlilDnsWebApplicationFactory.AdminPassword
        );

    private async Task<HttpClient> SignInAsync(string userName, string password)
    {
        HttpClient client = factory.CreateClient();
        try
        {
            using HttpResponseMessage response = await client.PostAsJsonAsync(
                "/api/auth/login",
                new LoginRequest(userName, password)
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
}
