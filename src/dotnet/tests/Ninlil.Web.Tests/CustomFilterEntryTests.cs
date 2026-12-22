using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Server.Filtering;
using Ninlil.Web.Models;

// Define our namespace.
namespace Ninlil.Web.Tests;

/// <summary>
///     Exercises custom list creation, permission checks and idempotency over HTTP on the shared
///     host, and verifies the resulting block through its UDP listener.
/// </summary>
[Collection(WebTestCollection.Name)]
public class CustomFilterEntryTests(NinlilDnsWebApplicationFactory factory)
{
    private const string Endpoint = "/api/filter-lists/custom-entries";

    /// <summary>Reads the entry payload over HTTP, including on a host without the endpoint.</summary>
    public record EntryResult(FilterListEntryDetail Entry, string ListName, bool IsDisabled);

    /// <summary>Manual edits and one-click writes use the same domain identity on a built-in list.</summary>
    [Fact]
    public async Task CreateCustomEntry_AfterManualEdit_ReusesTheEditedDomainAndCanRestoreTheOriginal()
    {
        using HttpClient client = await SignInAsAdminAsync();
        string original = NewDomain();
        string edited = NewDomain();
        using HttpResponseMessage create = await client.PostAsJsonAsync(
            Endpoint,
            new { domain = original, action = "Block" }
        );
        create.EnsureSuccessStatusCode();
        FilterListEntryDetail first = (await create.Content.ReadFromJsonAsync<EntryResult>()).Entry;
        try
        {
            using HttpResponseMessage update = await client.PutAsJsonAsync(
                $"/api/filter-lists/{first.ListId}/entries/{first.Id}",
                new { value = edited.ToUpperInvariant() + "." }
            );
            update.EnsureSuccessStatusCode();
            using HttpResponseMessage repeat = await client.PostAsJsonAsync(
                Endpoint,
                new { domain = edited, action = "Block" }
            );
            Assert.Equal(HttpStatusCode.OK, repeat.StatusCode);
            Assert.Equal(
                first.Id,
                (await repeat.Content.ReadFromJsonAsync<EntryResult>()).Entry.Id
            );
            using HttpResponseMessage restore = await client.PostAsJsonAsync(
                Endpoint,
                new { domain = original, action = "Block" }
            );
            Assert.Equal(HttpStatusCode.Created, restore.StatusCode);
            Assert.NotEqual(
                first.Id,
                (await restore.Content.ReadFromJsonAsync<EntryResult>()).Entry.Id
            );
        }
        finally
        {
            await DeleteListAsync(client, first.ListId);
        }
    }

    /// <summary>
    ///     Repeating a block request keeps one entry in the managed list, and the stored rule
    ///     changes the DNS response.
    /// </summary>
    [Fact]
    public async Task CreateCustomEntry_FirstBlockAndRepeat_CreatesOneEntryAndFiltersDns()
    {
        using HttpClient client = await SignInAsAdminAsync();
        string domain = NewDomain();
        Guid? listId = null;
        IOptionsMonitorCache<DnsFilterOptions> cache = factory.Services.GetRequiredService<
            IOptionsMonitorCache<DnsFilterOptions>
        >();
        string optionsName = Microsoft.Extensions.Options.Options.DefaultName;
        cache.TryRemove(optionsName);
        cache.TryAdd(
            optionsName,
            new DnsFilterOptions
            {
                Enable = true,
                BlockResponseMode = DnsFilterBlockResponseModeEnum.SinkholeAddress,
                SinkholeAddressV4 = "192.0.2.213",
            }
        );

        try
        {
            // Warm the list selection before creating the built-in list.
            DnsMessage before = await QueryAsync(domain);
            Assert.DoesNotContain(
                before.Answers,
                record => record.Data.SequenceEqual(new byte[] { 192, 0, 2, 213 })
            );

            using HttpResponseMessage create = await client.PostAsJsonAsync(
                Endpoint,
                new { domain, action = "Block" }
            );
            Assert.Equal(HttpStatusCode.Created, create.StatusCode);
            EntryResult first = await create.Content.ReadFromJsonAsync<EntryResult>();
            listId = first.Entry.ListId;
            Assert.Equal("Custom block", first.ListName);
            Assert.False(first.IsDisabled);

            using HttpResponseMessage repeat = await client.PostAsJsonAsync(
                Endpoint,
                new { domain = domain.ToUpperInvariant() + ".", action = "Block" }
            );
            Assert.Equal(HttpStatusCode.OK, repeat.StatusCode);
            EntryResult second = await repeat.Content.ReadFromJsonAsync<EntryResult>();
            Assert.Equal(first.Entry.Id, second.Entry.Id);

            PagedResult<FilterListEntryDetail> entries = await client.GetFromJsonAsync<
                PagedResult<FilterListEntryDetail>
            >($"/api/filter-lists/{listId}/entries");
            Assert.Equal(
                first.Entry.Id,
                Assert.Single(entries.Items, entry => entry.Value == domain).Id
            );

            DnsMessage reply = await QueryAsync(domain);
            Assert.Equal(DnsResponseCodeEnum.NoError, reply.ResponseCode);
            Assert.Equal(new byte[] { 192, 0, 2, 213 }, Assert.Single(reply.Answers).Data);
            Assert.Null(reply.Edns);

            // A client cookie exercises the pipeline's OPT merge after the filter denies the query.
            byte[] clientCookie = [1, 2, 3, 4, 5, 6, 7, 8];
            DnsEdnsOption cookie = new((ushort)EdnsOptionCodeEnum.Cookie, clientCookie);
            DnsMessage withCookie = await QueryAsync(
                domain,
                new DnsEdnsOptions(0, 1232, false, [cookie])
            );
            Assert.Equal(reply.ResponseCode, withCookie.ResponseCode);
            Assert.Equal(Assert.Single(reply.Answers).Data, Assert.Single(withCookie.Answers).Data);
            DnsEdnsOption error = Assert.Single(
                withCookie.Edns.Options,
                option => option.Code == (ushort)EdnsOptionCodeEnum.ExtendedDnsError
            );
            Assert.Equal(new byte[] { 0, 15 }, error.Data);
            DnsEdnsOption returnedCookie = Assert.Single(
                withCookie.Edns.Options,
                option => option.Code == (ushort)EdnsOptionCodeEnum.Cookie
            );
            Assert.True(returnedCookie.Data.Length > clientCookie.Length);
            Assert.Equal(clientCookie, returnedCookie.Data[..clientCookie.Length]);
        }
        finally
        {
            cache.TryRemove(optionsName);
            if (listId is { } id)
                await DeleteListAsync(client, id);
        }
    }

    /// <summary>
    ///     Concurrent custom allow requests converge on one entry, and another request preserves a
    ///     disabled list.
    /// </summary>
    [Fact]
    public async Task CreateCustomEntry_ConcurrentRequestsAndDisabledList_PreservesOneEntryAndDisabledState()
    {
        using HttpClient client = await SignInAsAdminAsync();
        string domain = NewDomain();
        Guid? listId = null;
        try
        {
            HttpResponseMessage[] responses = await Task.WhenAll(
                client.PostAsJsonAsync(Endpoint, new { domain, action = "Allow" }),
                client.PostAsJsonAsync(Endpoint, new { domain, action = "Allow" })
            );
            using HttpResponseMessage firstResponse = responses[0];
            using HttpResponseMessage secondResponse = responses[1];
            EntryResult first = firstResponse.IsSuccessStatusCode
                ? await firstResponse.Content.ReadFromJsonAsync<EntryResult>()
                : null;
            listId = first?.Entry.ListId;
            EntryResult second = secondResponse.IsSuccessStatusCode
                ? await secondResponse.Content.ReadFromJsonAsync<EntryResult>()
                : null;
            listId ??= second?.Entry.ListId;

            Assert.Equal(
                new[] { HttpStatusCode.OK, HttpStatusCode.Created },
                responses.Select(response => response.StatusCode).Order()
            );
            Assert.Equal("Custom allow", first.ListName);
            Assert.Equal(first.Entry.Id, second.Entry.Id);

            using HttpResponseMessage disable = await client.PatchAsJsonAsync(
                $"/api/filter-lists/{listId}",
                new { isDisabled = true }
            );
            Assert.Equal(HttpStatusCode.NoContent, disable.StatusCode);

            using HttpResponseMessage add = await client.PostAsJsonAsync(
                Endpoint,
                new { domain = NewDomain(), action = "Allow" }
            );
            Assert.Equal(HttpStatusCode.Created, add.StatusCode);
            EntryResult added = await add.Content.ReadFromJsonAsync<EntryResult>();
            Assert.True(added.IsDisabled);
            Assert.Equal(listId, added.Entry.ListId);

            await DeleteListAsync(client, listId.Value);
            using HttpResponseMessage recreate = await client.PostAsJsonAsync(
                Endpoint,
                new { domain, action = "Allow" }
            );
            Assert.Equal(HttpStatusCode.Created, recreate.StatusCode);
            EntryResult recreated = await recreate.Content.ReadFromJsonAsync<EntryResult>();
            Assert.Equal(listId, recreated.Entry.ListId);
            Assert.Equal(first.Entry.Id, recreated.Entry.Id);
            Assert.False(recreated.IsDisabled);
            using HttpResponseMessage repurpose = await client.PatchAsJsonAsync(
                $"/api/filter-lists/{listId}",
                new { action = "Block" }
            );
            Assert.Equal(HttpStatusCode.NoContent, repurpose.StatusCode);
            using HttpResponseMessage conflict = await client.PostAsJsonAsync(
                Endpoint,
                new { domain = NewDomain(), action = "Allow" }
            );
            Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        }
        finally
        {
            if (listId is { } id)
                await DeleteListAsync(client, id);
        }
    }

    /// <summary>
    ///     An invalid custom entry request fails validation before a list entry is created.
    /// </summary>
    [Theory]
    [InlineData(" ", "Block")]
    [InlineData("domain.example.test", null)]
    [InlineData("domain.example.test", "Drop")]
    public async Task CreateCustomEntry_InvalidRequest_ReturnsBadRequest(
        string domain,
        string action
    )
    {
        using HttpClient client = await SignInAsAdminAsync();
        using HttpResponseMessage response = await client.PostAsJsonAsync(
            Endpoint,
            new { domain, action }
        );
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    /// <summary>
    ///     A domain that exceeds the DNS name limit is rejected by the API.
    /// </summary>
    [Fact]
    public async Task CreateCustomEntry_OverlongDomain_ReturnsBadRequest()
    {
        using HttpClient client = await SignInAsAdminAsync();
        using HttpResponseMessage response = await client.PostAsJsonAsync(
            Endpoint,
            new { domain = new string('a', 254), action = "Block" }
        );
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    /// <summary>
    ///     Sign-in alone does not grant permission to create a custom filtering entry.
    /// </summary>
    [Fact]
    public async Task CreateCustomEntry_SignedInWithoutWritePermission_ReturnsForbidden()
    {
        using HttpClient admin = await SignInAsAdminAsync();
        string userName = $"filter-permission-{Guid.NewGuid():N}";
        const string password = "Filter-Test-Password-1234!";
        using HttpResponseMessage create = await admin.PostAsJsonAsync(
            "/api/users",
            new CreateUserRequest(userName, password, $"{userName}@localhost.local", "Filter test")
        );
        create.EnsureSuccessStatusCode();
        UserSummary user = await create.Content.ReadFromJsonAsync<UserSummary>();
        try
        {
            using HttpClient reader = await SignInAsync(userName, password);
            using HttpResponseMessage response = await reader.PostAsJsonAsync(
                Endpoint,
                new { domain = NewDomain(), action = "Allow" }
            );
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
        finally
        {
            using HttpResponseMessage delete = await admin.DeleteAsync($"/api/users/{user.Id}");
            delete.EnsureSuccessStatusCode();
        }
    }

    private async Task<DnsMessage> QueryAsync(string domain, DnsEdnsOptions edns = null)
    {
        DnsMessage query = new()
        {
            Edns = edns,
            Id = (ushort)Random.Shared.Next(1, ushort.MaxValue),
            Questions =
            {
                new DnsQuestion(
                    DnsName.Parse(domain),
                    DnsResourceRecordTypeEnum.A,
                    DnsClassEnum.Internet
                ),
            },
        };
        using UdpClient socket = new(new IPEndPoint(IPAddress.Loopback, 0));
        socket.Connect(IPAddress.Loopback, factory.PlainDnsPort);
        byte[] packet = DnsMessageWriter.Write(query);
        await socket.SendAsync(packet, packet.Length);
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
        UdpReceiveResult result = await socket.ReceiveAsync(timeout.Token);
        DnsMessage response = DnsMessageReader.Read(result.Buffer);
        Assert.Equal(query.Id, response.Id);
        return response;
    }

    private static string NewDomain() => $"custom-{Guid.NewGuid():N}.example.test";

    private static async Task DeleteListAsync(HttpClient client, Guid id)
    {
        using HttpResponseMessage delete = await client.DeleteAsync($"/api/filter-lists/{id}");
        if (delete.StatusCode != HttpStatusCode.NotFound)
            delete.EnsureSuccessStatusCode();
    }

    private Task<HttpClient> SignInAsAdminAsync() =>
        SignInAsync(
            NinlilDnsWebApplicationFactory.AdminUserName,
            NinlilDnsWebApplicationFactory.AdminPassword
        );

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
}
