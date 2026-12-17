using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Server.Authoritative.Cache;
using Ninlil.Dns.Server.Filtering;
using Ninlil.Web.Models;

// Define our namespace.
namespace Ninlil.Web.Tests;

/// <summary>
///     Tests the authenticated query-log API using UDP requests through the shared host and
///     its background log writer. A stored fixture covers filtering by a configured upstream label.
/// </summary>
[Collection(WebTestCollection.Name)]
public sealed class QueryLogOutcomeTests(NinlilDnsWebApplicationFactory factory)
{
    private const string QueryLogPath = "/api/query-log";
    private static readonly IPAddress FilteredAddress = IPAddress.Parse("127.0.0.13");

    /// <summary>Reports the policy and sinkhole answer for a domain blocked by a local list.</summary>
    [Fact]
    public async Task Search_AfterDomainBlock_ReturnsMatchingPolicyAndAnswer()
    {
        using HttpClient client = await CreateAuthenticatedClientAsync();
        string suffix = Guid.NewGuid().ToString("N");
        string domain = $"blocked-{suffix}.example.test";
        string listName = $"Log block list {suffix}";
        IOptionsMonitorCache<DnsFilterOptions> optionsCache = factory.Services.GetRequiredService<
            IOptionsMonitorCache<DnsFilterOptions>
        >();

        // The shared host omits the runtime settings file from its configuration sources.
        // Override the options cache for this test, then let it reload the configured values.
        optionsCache.TryRemove(Microsoft.Extensions.Options.Options.DefaultName);
        optionsCache.TryAdd(
            Microsoft.Extensions.Options.Options.DefaultName,
            new DnsFilterOptions
            {
                Enable = true,
                BlockResponseMode = DnsFilterBlockResponseModeEnum.SinkholeAddress,
            }
        );

        Guid? groupId = null;
        Guid? listId = null;
        try
        {
            groupId = (
                await PostAsync<ClientGroupDetail>(
                    client,
                    "/api/client-groups",
                    new { name = $"log-clients-{suffix}" }
                )
            ).Id;
            await PostAsync(
                client,
                $"/api/client-groups/{groupId}/networks",
                new { cidr = $"{FilteredAddress}/32" }
            );
            listId = (
                await PostAsync<FilterListDetail>(
                    client,
                    "/api/filter-lists",
                    new
                    {
                        name = listName,
                        kind = "Domain",
                        action = "Block",
                        source = "Local",
                    }
                )
            ).Id;
            await PostAsync(client, $"/api/filter-lists/{listId}/entries", new { value = domain });
            await PostAsync(
                client,
                $"/api/client-groups/{groupId}/list-assignments",
                new { listId }
            );

            DnsMessage reply = await SendDnsAsync(
                Request(domain, DnsResourceRecordTypeEnum.A, DnsOpcodeEnum.Query),
                FilteredAddress
            );
            Assert.Equal(DnsResponseCodeEnum.NoError, reply.ResponseCode);
            Assert.Equal(new byte[4], Assert.Single(reply.Answers).Data);
            await WaitForRowsAsync(client, domain, minimumRows: 1);

            PagedResult<JsonElement> blocked = await SearchAsync(client, domain, "blocked=true");
            JsonElement entry = Assert.Single(blocked.Items);
            Assert.True(entry.TryGetProperty("answerSource", out JsonElement answerSource));
            Assert.Equal("Blocked", answerSource.GetString());
            Assert.Equal("Query", entry.GetProperty("opcode").GetString());
            Assert.Equal("DomainList", entry.GetProperty("blockKind").GetString());
            Assert.Equal(listId.Value, entry.GetProperty("blockListId").GetGuid());
            Assert.Equal(listName, entry.GetProperty("blockListName").GetString());
            Assert.Equal(domain, entry.GetProperty("blockRule").GetString().TrimEnd('.'));
            Assert.Contains("0.0.0.0", entry.GetProperty("answerSummary").GetString());
            Assert.True(entry.GetProperty("elapsedMicroseconds").GetInt64() > 0);
            Assert.False(entry.GetProperty("isAuthenticData").GetBoolean());

            Assert.Single((await SearchAsync(client, domain, "answerSource=Blocked")).Items);
            Assert.Single((await SearchAsync(client, domain, $"blockListId={listId}")).Items);
        }
        finally
        {
            optionsCache.TryRemove(Microsoft.Extensions.Options.Options.DefaultName);
            if (groupId is not null)
                (await client.DeleteAsync($"/api/client-groups/{groupId}")).Dispose();
            if (listId is not null)
                (await client.DeleteAsync($"/api/filter-lists/{listId}")).Dispose();
        }
    }

    /// <summary>A query and an update with the same SOA question are separately searchable.</summary>
    [Fact]
    public async Task Search_WithUpdateOpcode_FindsAnAcceptedUpdateWithoutTheSoaLookup()
    {
        using HttpClient client = await CreateAuthenticatedClientAsync();
        string domain = $"logged-update-{Guid.NewGuid():N}.example.test";
        ZoneDetail zone = await PostAsync<ZoneDetail>(
            client,
            "/api/zones",
            new
            {
                name = domain,
                type = "Primary",
                dynamicUpdateEnabled = true,
                unsignedUpdateNetworks = new[] { "127.0.0.1/32" },
            }
        );
        try
        {
            await PostAsync(
                client,
                $"/api/zones/{zone.Id}/records",
                new
                {
                    name = domain,
                    type = "SOA",
                    timeToLiveSeconds = 300,
                    data = new
                    {
                        primaryNameServer = $"ns.{domain}",
                        responsiblePersonMailbox = $"admin.{domain}",
                        serial = 1,
                        refreshSeconds = 3600,
                        retrySeconds = 600,
                        expireSeconds = 604800,
                        minimumTtlSeconds = 300,
                    },
                }
            );
            // Zone changes reach the resolver asynchronously. Probing over UDP would add
            // extra queries to the log and invalidate the one-query, one-update assertion.
            AuthoritativeZoneCache cache =
                factory.Services.GetRequiredService<AuthoritativeZoneCache>();
            DnsName apex = DnsName.Parse(domain);
            using CancellationTokenSource ready = new(TimeSpan.FromSeconds(15));
            while (
                cache.FindZone(apex) is not { } cached
                || cached.Zone.Id != zone.Id
                || cached.GetRecords(apex, DnsResourceRecordTypeEnum.Soa).Count == 0
            )
                await Task.Delay(TimeSpan.FromMilliseconds(50), ready.Token);

            DnsMessage query = Request(domain, DnsResourceRecordTypeEnum.Soa, DnsOpcodeEnum.Query);
            Assert.Equal(
                DnsResponseCodeEnum.NoError,
                (await SendDnsAsync(query, IPAddress.Loopback)).ResponseCode
            );

            DnsMessage update = Request(
                domain,
                DnsResourceRecordTypeEnum.Soa,
                DnsOpcodeEnum.Update
            );
            update.AuthorityRecords.Add(
                new DnsResourceRecord(
                    DnsName.Parse($"added.{domain}"),
                    DnsResourceRecordTypeEnum.A,
                    DnsClassEnum.Internet,
                    60,
                    [192, 0, 2, 45]
                )
            );
            DnsMessage reply = await SendDnsAsync(update, IPAddress.Loopback);
            Assert.Equal(DnsResponseCodeEnum.NoError, reply.ResponseCode);
            Assert.Equal(DnsOpcodeEnum.Update, reply.Opcode);
            await WaitForRowsAsync(client, domain, minimumRows: 2);

            PagedResult<JsonElement> updates = await SearchAsync(client, domain, "opcode=Update");
            JsonElement entry = Assert.Single(updates.Items);
            Assert.Equal("Update", entry.GetProperty("opcode").GetString());
            Assert.Equal("SOA", entry.GetProperty("queriedType").GetString());
            Assert.Equal("Authoritative", entry.GetProperty("answerSource").GetString());
            Assert.Equal(
                "Query",
                Assert
                    .Single((await SearchAsync(client, domain, "opcode=Query")).Items)
                    .GetProperty("opcode")
                    .GetString()
            );
        }
        finally
        {
            (await client.DeleteAsync($"/api/zones/{zone.Id}")).Dispose();
        }
    }

    /// <summary>Search and count apply the policy filters to the stored outcome.</summary>
    [Theory]
    [InlineData("blocked=false", 1)]
    [InlineData("answerSource=Blocked", 1)]
    [InlineData("blockListId", 1)]
    [InlineData("upstream=Home%20resolver", 1)]
    [InlineData("upstream=home%20resolver", 0)]
    public async Task Search_WithOutcomeFilter_AppliesTheFilterToItemsAndCount(
        string filter,
        int expectedCount
    )
    {
        using HttpClient client = await CreateAuthenticatedClientAsync();
        string domain = $"recorded-{Guid.NewGuid():N}.example.test.";
        Guid listId = Guid.NewGuid();
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        IDnsQueryLogRepository repository =
            scope.ServiceProvider.GetRequiredService<IDnsQueryLogRepository>();

        await repository.AddAsync(StoredEntry(domain, DnsAnswerSourceEnum.Blocked, listId));
        await repository.AddAsync(
            StoredEntry(domain, DnsAnswerSourceEnum.Forwarder, upstream: "Home resolver")
        );
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();

        PagedResult<JsonElement> page = await SearchAsync(
            client,
            domain,
            filter == "blockListId" ? $"blockListId={listId}" : filter
        );
        Assert.Equal(expectedCount, page.Items.Count);
        Assert.Equal(expectedCount, page.TotalCount);
    }

    /// <summary>The API rejects unknown operation and source filter values.</summary>
    [Theory]
    [InlineData("answerSource")]
    [InlineData("opcode")]
    public async Task Search_WithUnknownOutcomeEnum_ReturnsBadRequest(string parameter)
    {
        using HttpClient client = await CreateAuthenticatedClientAsync();
        using HttpResponseMessage response = await client.GetAsync(
            $"{QueryLogPath}?{parameter}=UnknownOutcome"
        );
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    private static DnsQueryLogEntryEntity StoredEntry(
        string domain,
        DnsAnswerSourceEnum source,
        Guid? blockListId = null,
        string upstream = null
    ) =>
        new()
        {
            Id = Guid.NewGuid(),
            OccurredAtUtc = DateTimeOffset.UtcNow,
            CreatedAtUtc = DateTimeOffset.UtcNow,
            QueriedName = domain,
            QueriedType = DnsResourceRecordTypeEnum.A,
            Protocol = DnsTransportProtocolEnum.Udp,
            AnswerSource = source,
            BlockListId = blockListId,
            Upstream = upstream,
        };

    private static DnsMessage Request(
        string name,
        DnsResourceRecordTypeEnum type,
        DnsOpcodeEnum opcode
    ) =>
        new()
        {
            Id = (ushort)Random.Shared.Next(1, ushort.MaxValue),
            Opcode = opcode,
            Questions = { new DnsQuestion(DnsName.Parse(name), type, DnsClassEnum.Internet) },
        };

    private async Task<DnsMessage> SendDnsAsync(DnsMessage request, IPAddress source)
    {
        using UdpClient socket = new(new IPEndPoint(source, 0));
        socket.Connect(IPAddress.Loopback, factory.PlainDnsPort);
        byte[] bytes = DnsMessageWriter.Write(request);
        await socket.SendAsync(bytes, bytes.Length);
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(15));
        UdpReceiveResult datagram = await socket.ReceiveAsync(timeout.Token);
        DnsMessage reply = DnsMessageReader.Read(datagram.Buffer);
        Assert.Equal(request.Id, reply.Id);
        Assert.True(reply.IsResponse);
        return reply;
    }

    private static async Task<PagedResult<JsonElement>> SearchAsync(
        HttpClient client,
        string domain,
        string filter = null
    ) =>
        await client.GetFromJsonAsync<PagedResult<JsonElement>>(
            $"{QueryLogPath}?domain={Uri.EscapeDataString(domain)}&{filter}"
        );

    /// <summary>Waits for the background log writer using the domain filter shared by all rows.</summary>
    private static async Task WaitForRowsAsync(HttpClient client, string domain, int minimumRows)
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(15));
        while ((await SearchAsync(client, domain)).Items.Count < minimumRows)
            await Task.Delay(TimeSpan.FromMilliseconds(100), timeout.Token);
    }

    private static async Task<T> PostAsync<T>(HttpClient client, string path, object body)
    {
        using HttpResponseMessage response = await client.PostAsJsonAsync(path, body);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<T>();
    }

    private static async Task PostAsync(HttpClient client, string path, object body)
    {
        using HttpResponseMessage response = await client.PostAsJsonAsync(path, body);
        response.EnsureSuccessStatusCode();
    }

    private async Task<HttpClient> CreateAuthenticatedClientAsync()
    {
        HttpClient client = factory.CreateClient();
        LoginResponse login = await PostAsync<LoginResponse>(
            client,
            "/api/auth/login",
            new LoginRequest(
                NinlilDnsWebApplicationFactory.AdminUserName,
                NinlilDnsWebApplicationFactory.AdminPassword
            )
        );
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            login.AccessToken
        );
        return client;
    }
}
