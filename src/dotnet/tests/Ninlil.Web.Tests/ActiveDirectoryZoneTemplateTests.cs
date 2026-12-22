using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Common.Wire.Records;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Web.Models;

// Define our namespace.
namespace Ninlil.Web.Tests;

/// <summary>
///     Exercises Active Directory zone provisioning through HTTP and verifies the committed
///     locator records through the shared host's real UDP listener.
/// </summary>
[Collection(WebTestCollection.Name)]
public sealed class ActiveDirectoryZoneTemplateTests(NinlilDnsWebApplicationFactory factory)
{
    private const string Endpoint = "/api/zones/templates/active-directory";
    private const string Realm = "TEST.EXAMPLE";

    /// <summary>
    ///     The fixture queries the generated locator records over UDP and verifies that template
    ///     records are static.
    /// </summary>
    [Fact]
    public async Task Create_WithLocatorRecords_ServesTheProvisionedZonesOverUdp()
    {
        using HttpClient client = await SignInAsync(
            NinlilDnsWebApplicationFactory.AdminUserName,
            NinlilDnsWebApplicationFactory.AdminPassword
        );
        string domain = NewDomain();
        string child = $"_msdcs.{domain}";
        string target = $"dc.{domain}";
        string[] addresses = ["192.0.2.41", "2001:db8::41"];
        (Guid parentId, Guid childId) = await CreateZonesAsync(
            client,
            new
            {
                domain,
                realm = Realm,
                addLocatorRecords = true,
                domainControllers = new[] { new { hostName = target, addresses } },
            }
        );

        await AssertZonePolicyAsync(client, parentId, domain);
        await AssertZonePolicyAsync(client, childId, child);

        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        IRecordRepository repository =
            scope.ServiceProvider.GetRequiredService<IRecordRepository>();
        IReadOnlyList<RecordEntity> parentRecords = await repository.ListByZoneIdAsync(parentId);
        IReadOnlyList<RecordEntity> childRecords = await repository.ListByZoneIdAsync(childId);
        AssertApex(parentRecords, domain);
        AssertApex(childRecords, child);
        Assert.Contains(
            parentRecords,
            record =>
                record.Type == DnsResourceRecordTypeEnum.NS
                && DnsName.Parse(record.Name) == DnsName.Parse(child)
        );

        (string Owner, ushort Port)[] locators =
        [
            ($"_ldap._tcp.{domain}", 389),
            ($"_kerberos._tcp.{domain}", 88),
            ($"_kerberos._udp.{domain}", 88),
            ($"_kpasswd._tcp.{domain}", 464),
            ($"_kpasswd._udp.{domain}", 464),
            ($"_gc._tcp.{domain}", 3268),
            ($"_ldap._tcp.dc.{child}", 389),
        ];
        Assert.All(
            parentRecords.Concat(childRecords),
            record => Assert.Null(record.DynamicRefreshedUtc)
        );
        Assert.Contains(
            parentRecords,
            record => record.Name == target && record.Type == DnsResourceRecordTypeEnum.A
        );
        Assert.Contains(
            parentRecords,
            record => record.Name == target && record.Type == DnsResourceRecordTypeEnum.Aaaa
        );

        foreach ((string owner, ushort port) in locators)
        {
            Assert.Contains(
                owner.EndsWith($".{child}", StringComparison.Ordinal)
                    ? childRecords
                    : parentRecords,
                record =>
                    record.Type == DnsResourceRecordTypeEnum.Srv
                    && DnsName.Parse(record.Name) == DnsName.Parse(owner)
            );
            DnsResourceRecord record = Assert.Single(
                await QueryAsync(owner, DnsResourceRecordTypeEnum.Srv)
            );
            SrvRecordData locator = Assert.IsType<SrvRecordData>(
                new SrvRecordDataCodec().Read(record.Data)
            );
            Assert.Equal(DnsName.Parse(target), locator.Target);
            Assert.Equal(port, locator.Port);
        }

        DnsResourceRecord ipv4 = Assert.Single(
            await QueryAsync(target, DnsResourceRecordTypeEnum.A)
        );
        DnsResourceRecord ipv6 = Assert.Single(
            await QueryAsync(target, DnsResourceRecordTypeEnum.Aaaa)
        );
        Assert.Equal(IPAddress.Parse(addresses[0]).GetAddressBytes(), ipv4.Data);
        Assert.Equal(IPAddress.Parse(addresses[1]).GetAddressBytes(), ipv6.Data);
    }

    /// <summary>
    ///     Omitting locator records leaves only the SOA and NS data in the provisioned zones.
    /// </summary>
    [Fact]
    public async Task Create_WithoutLocatorRecords_ProvisionsOnlySoaAndNameServers()
    {
        using HttpClient client = await SignInAsync(
            NinlilDnsWebApplicationFactory.AdminUserName,
            NinlilDnsWebApplicationFactory.AdminPassword
        );
        string domain = NewDomain();
        (Guid parentId, Guid childId) = await CreateZonesAsync(
            client,
            new { domain, realm = Realm }
        );

        await AssertZonePolicyAsync(client, parentId, domain);
        await AssertZonePolicyAsync(client, childId, $"_msdcs.{domain}");

        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        IRecordRepository repository =
            scope.ServiceProvider.GetRequiredService<IRecordRepository>();
        IReadOnlyList<RecordEntity> parent = await repository.ListByZoneIdAsync(parentId);
        IReadOnlyList<RecordEntity> child = await repository.ListByZoneIdAsync(childId);
        AssertApex(parent, domain);
        AssertApex(child, $"_msdcs.{domain}");
        Assert.All(
            parent.Concat(child),
            record =>
                Assert.True(
                    record.Type is DnsResourceRecordTypeEnum.Soa or DnsResourceRecordTypeEnum.NS
                )
        );
    }

    /// <summary>
    ///     Renaming both zones frees their original names for a separate template provision with
    ///     new IDs.
    /// </summary>
    [Fact]
    public async Task Create_BothZonesRenamed_AllowsReuseOfTheirNames()
    {
        using HttpClient client = await SignInAsync(
            NinlilDnsWebApplicationFactory.AdminUserName,
            NinlilDnsWebApplicationFactory.AdminPassword
        );
        string domain = NewDomain();
        object request = new { domain, realm = Realm };
        (Guid parentId, Guid childId) = await CreateZonesAsync(client, request);
        string moved = NewDomain();
        foreach (
            (Guid id, string name) in new[] { (parentId, moved), (childId, $"_msdcs.{moved}") }
        )
        {
            using HttpResponseMessage rename = await client.PatchAsJsonAsync(
                $"/api/zones/{id}",
                new { name }
            );
            Assert.Equal(HttpStatusCode.NoContent, rename.StatusCode);
        }

        (Guid newParent, Guid newChild) = await CreateZonesAsync(client, request);
        Assert.NotEqual(parentId, newParent);
        Assert.NotEqual(childId, newChild);
        await AssertZonePolicyAsync(client, parentId, moved);
        await AssertZonePolicyAsync(client, childId, $"_msdcs.{moved}");
    }

    /// <summary>
    ///     A conflicting second create leaves both existing zones and their journals intact.
    /// </summary>
    [Fact]
    public async Task Create_RepeatedRequest_ReturnsConflictWithoutChangingEitherZone()
    {
        using HttpClient client = await SignInAsync(
            NinlilDnsWebApplicationFactory.AdminUserName,
            NinlilDnsWebApplicationFactory.AdminPassword
        );
        string domain = NewDomain();
        object request = new { domain, realm = Realm };
        (Guid parentId, Guid childId) = await CreateZonesAsync(client, request);
        (Guid[] Records, Guid[] Journal) parentBefore = await SnapshotAsync(parentId);
        (Guid[] Records, Guid[] Journal) childBefore = await SnapshotAsync(childId);
        Assert.Single(parentBefore.Journal);
        Assert.Single(childBefore.Journal);

        using HttpResponseMessage duplicate = await client.PostAsJsonAsync(Endpoint, request);
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);

        (Guid[] Records, Guid[] Journal) parentAfter = await SnapshotAsync(parentId);
        (Guid[] Records, Guid[] Journal) childAfter = await SnapshotAsync(childId);
        Assert.Equal(parentBefore.Records, parentAfter.Records);
        Assert.Equal(parentBefore.Journal, parentAfter.Journal);
        Assert.Equal(childBefore.Records, childAfter.Records);
        Assert.Equal(childBefore.Journal, childAfter.Journal);
    }

    /// <summary>
    ///     An existing child prevents the operation from leaving a newly created parent behind.
    /// </summary>
    [Fact]
    public async Task Create_EquivalentChildAlreadyExists_ReturnsConflictWithoutCreatingParent()
    {
        using HttpClient client = await SignInAsync(
            NinlilDnsWebApplicationFactory.AdminUserName,
            NinlilDnsWebApplicationFactory.AdminPassword
        );
        string domain = NewDomain();
        string name = $"_MsDcS.{domain.ToUpperInvariant()}.";
        using HttpResponseMessage child = await client.PostAsJsonAsync(
            "/api/zones",
            new { name, type = "Primary" }
        );
        Assert.Equal(HttpStatusCode.Created, child.StatusCode);
        ZoneDetail existing = await child.Content.ReadFromJsonAsync<ZoneDetail>();
        (Guid[] Records, Guid[] Journal) before = await SnapshotAsync(existing.Id);

        using HttpResponseMessage conflict = await client.PostAsJsonAsync(
            Endpoint,
            new { domain, realm = Realm }
        );
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);

        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        IZoneRepository repository = scope.ServiceProvider.GetRequiredService<IZoneRepository>();
        Assert.Null(await repository.FindByNameAsync(domain));
        Assert.Null(await repository.FindByNameAsync($"_msdcs.{domain}"));
        (Guid[] Records, Guid[] Journal) after = await SnapshotAsync(existing.Id);
        Assert.Equal(before.Records, after.Records);
        Assert.Equal(before.Journal, after.Journal);
    }

    /// <summary>
    ///     A token with the read grant alone cannot provision either zone.
    /// </summary>
    [Fact]
    public async Task Create_CallerOnlyHasZonesRead_ReturnsForbidden()
    {
        using HttpClient administrator = await SignInAsync(
            NinlilDnsWebApplicationFactory.AdminUserName,
            NinlilDnsWebApplicationFactory.AdminPassword
        );
        string userName = $"ad-reader-{Guid.NewGuid():N}";
        const string password = "Ad-Template-Test-Password-1234!";
        using HttpResponseMessage created = await administrator.PostAsJsonAsync(
            "/api/users",
            new CreateUserRequest(
                userName,
                password,
                $"{userName}@localhost.local",
                "Template reader"
            )
        );
        created.EnsureSuccessStatusCode();
        UserSummary user = await created.Content.ReadFromJsonAsync<UserSummary>();
        using HttpResponseMessage granted = await administrator.PostAsJsonAsync(
            $"/api/users/{user.Id}/permissions",
            new UserPermissionRequest("zones:read")
        );
        Assert.Equal(HttpStatusCode.NoContent, granted.StatusCode);

        using HttpClient caller = await SignInAsync(userName, password);
        using HttpResponseMessage forbidden = await caller.PostAsJsonAsync(
            Endpoint,
            new { domain = NewDomain(), realm = Realm }
        );
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
    }

    /// <summary>
    ///     The create endpoint rejects invalid names, missing controllers and malformed addresses.
    /// </summary>
    [Theory]
    [InlineData("realm-wildcard")]
    [InlineData("invalid-domain")]
    [InlineData("derived-name-too-long")]
    [InlineData("missing-controllers")]
    [InlineData("invalid-controller")]
    [InlineData("out-of-zone-controller")]
    [InlineData("controller-without-addresses")]
    [InlineData("invalid-address")]
    public async Task Create_InvalidTemplateRequest_ReturnsBadRequest(string invalid)
    {
        using HttpClient client = await SignInAsync(
            NinlilDnsWebApplicationFactory.AdminUserName,
            NinlilDnsWebApplicationFactory.AdminPassword
        );
        string domain = NewDomain();
        string realm = invalid == "realm-wildcard" ? "*.EXAMPLE" : Realm;
        if (invalid == "invalid-domain")
            domain = $"{domain}..";
        if (invalid == "derived-name-too-long")
            domain = string.Join(
                '.',
                new string('a', 63),
                new string('b', 63),
                new string('c', 63),
                new string('d', 59)
            );

        string hostName = invalid switch
        {
            "invalid-controller" => $"dc..{domain}",
            "out-of-zone-controller" => "dc.outside.test",
            _ => $"dc.{domain}",
        };
        string[] addresses = invalid switch
        {
            "controller-without-addresses" => [],
            "invalid-address" => ["not-an-address"],
            _ => ["192.0.2.41"],
        };

        using HttpResponseMessage rejected = await client.PostAsJsonAsync(
            Endpoint,
            new
            {
                domain,
                realm,
                addLocatorRecords = true,
                domainControllers = invalid == "missing-controllers"
                    ? []
                    : new[] { new { hostName, addresses } },
            }
        );
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
    }

    private static string NewDomain() => $"ad-{Guid.NewGuid():N}.example.test";

    private static async Task<(Guid Parent, Guid Child)> CreateZonesAsync(
        HttpClient client,
        object body
    )
    {
        using HttpResponseMessage response = await client.PostAsJsonAsync(Endpoint, body);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        JsonElement ids = await response.Content.ReadFromJsonAsync<JsonElement>();
        Guid parent = ids.GetProperty("domainZoneId").GetGuid();
        Guid child = ids.GetProperty("msdcsZoneId").GetGuid();
        Assert.NotEqual(Guid.Empty, parent);
        Assert.NotEqual(Guid.Empty, child);
        Assert.NotEqual(parent, child);
        return (parent, child);
    }

    private static async Task AssertZonePolicyAsync(HttpClient client, Guid id, string name)
    {
        ZoneDetail zone = await client.GetFromJsonAsync<ZoneDetail>($"/api/zones/{id}");
        Assert.Equal(DnsName.Parse(name), DnsName.Parse(zone.Name));
        Assert.Equal(ZoneTypeEnum.Primary, zone.Type);
        Assert.True(zone.DynamicUpdateEnabled);
        Assert.True(zone.GssUpdateEnabled);
        Assert.Equal($"*@{Realm}", Assert.Single(zone.GssUpdatePrincipals));
        Assert.Empty(zone.UnsignedUpdateNetworks);
        Assert.True(zone.AgingEnabled);
        Assert.Equal(TimeSpan.FromDays(7), zone.AgingNoRefreshInterval);
        Assert.Equal(TimeSpan.FromDays(7), zone.AgingRefreshInterval);
    }

    private static void AssertApex(IReadOnlyList<RecordEntity> records, string name)
    {
        DnsName apex = DnsName.Parse(name);
        Assert.Single(
            records,
            record =>
                record.Type == DnsResourceRecordTypeEnum.Soa && DnsName.Parse(record.Name) == apex
        );
        Assert.Contains(
            records,
            record =>
                record.Type == DnsResourceRecordTypeEnum.NS && DnsName.Parse(record.Name) == apex
        );
    }

    private async Task<(Guid[] Records, Guid[] Journal)> SnapshotAsync(Guid zoneId)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        IRecordRepository records = scope.ServiceProvider.GetRequiredService<IRecordRepository>();
        IZoneChangeJournalRepository journal =
            scope.ServiceProvider.GetRequiredService<IZoneChangeJournalRepository>();
        return (
            (await records.ListByZoneIdAsync(zoneId)).Select(record => record.Id).Order().ToArray(),
            (await journal.ListSinceSerialAsync(zoneId, 0))
                .Select(entry => entry.Id)
                .Order()
                .ToArray()
        );
    }

    private async Task<HttpClient> SignInAsync(string userName, string password)
    {
        HttpClient client = factory.CreateClient();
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

    // Zone-change events refresh the authoritative cache asynchronously after the HTTP commit.
    // Retry briefly until the listener serves the new answer, then check the record on the wire.
    private async Task<IReadOnlyList<DnsResourceRecord>> QueryAsync(
        string owner,
        DnsResourceRecordTypeEnum type
    )
    {
        DnsName name = DnsName.Parse(owner);
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
        CancellationToken stoppingToken = timeout.Token;
        DnsMessage response = null;
        while (!stoppingToken.IsCancellationRequested)
        {
            using UdpClient socket = new(new IPEndPoint(IPAddress.Loopback, 0));
            socket.Connect(IPAddress.Loopback, factory.PlainDnsPort);
            DnsMessage query = new()
            {
                Id = (ushort)Random.Shared.Next(1, ushort.MaxValue),
                Opcode = DnsOpcodeEnum.Query,
                Questions = [new DnsQuestion(name, type, DnsClassEnum.Internet)],
            };
            using CancellationTokenSource attempt = CancellationTokenSource.CreateLinkedTokenSource(
                stoppingToken
            );
            attempt.CancelAfter(TimeSpan.FromMilliseconds(500));
            try
            {
                await socket.SendAsync(DnsMessageWriter.Write(query), attempt.Token);
                UdpReceiveResult result = await socket.ReceiveAsync(attempt.Token);
                response = DnsMessageReader.Read(result.Buffer);
                Assert.Equal(query.Id, response.Id);
                if (
                    response.IsAuthoritativeAnswer
                    && response.ResponseCode == DnsResponseCodeEnum.NoError
                    && response.Answers.Any(record => record.Name == name && record.Type == type)
                )
                    return
                    [
                        .. response.Answers.Where(record =>
                            record.Name == name && record.Type == type
                        ),
                    ];
                await Task.Delay(50, attempt.Token);
            }
            catch (OperationCanceledException) when (attempt.IsCancellationRequested)
            {
                // Give the cache time to converge before starting a fresh UDP transaction.
            }
        }

        Assert.Fail(
            $"No authoritative {type} answer for {owner}. Last DNS status: {response?.ResponseCode}."
        );
        return [];
    }
}
