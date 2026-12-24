using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Server.Authoritative.Journal;
using Ninlil.Web.Models;

// Define our namespace.
namespace Ninlil.Web.Tests;

/// <summary>
///     Exercises assignment, preservation, clearing and validation of record answer policies over
///     HTTP on the shared host, including changes to the zone and client group.
/// </summary>
[Collection(WebTestCollection.Name)]
public sealed class RecordAnswerPolicyTests(NinlilDnsWebApplicationFactory factory)
{
    /// <summary>Reads both policy fields on create, list and get and clears them independently.</summary>
    [Fact]
    public async Task RecordWrites_WithAnswerPolicy_RoundTripPreserveAndClear()
    {
        using HttpClient client = await SignInAsync();
        string zone = await CreateZoneAsync(client);
        Guid group = await CreateGroupAsync(client);
        string record = await CreateAddressAsync(
            client,
            zone,
            new
            {
                name = "@",
                type = "A",
                timeToLiveSeconds = 300,
                data = new { address = "192.0.2.40" },
                clientGroupId = group,
                failoverPriority = 0,
            }
        );

        string records = $"{zone}/records";
        PagedResult<JsonElement> page = await client.GetFromJsonAsync<PagedResult<JsonElement>>(
            records
        );
        JsonElement item = Assert.Single(
            page.Items,
            row =>
                row.GetProperty("id").GetGuid()
                == Guid.Parse(record[(record.LastIndexOf('/') + 1)..])
        );
        Assert.True(item.TryGetProperty("clientGroupId", out JsonElement savedGroup));
        Assert.True(item.TryGetProperty("failoverPriority", out JsonElement savedPriority));
        Assert.Equal(group, savedGroup.GetGuid());
        Assert.Equal(0, savedPriority.GetInt32());

        using HttpResponseMessage replaced = await client.PutAsJsonAsync(
            record,
            new
            {
                name = "@",
                type = "AAAA",
                timeToLiveSeconds = 500,
                data = new { address = "2001:db8::40" },
            }
        );
        Assert.Equal(HttpStatusCode.NoContent, replaced.StatusCode);

        using HttpResponseMessage patched = await client.PatchAsJsonAsync(
            record,
            new { comments = "Keep the existing policy." }
        );
        Assert.Equal(HttpStatusCode.NoContent, patched.StatusCode);
        JsonElement preserved = await client.GetFromJsonAsync<JsonElement>(record);
        Assert.True(preserved.TryGetProperty("clientGroupId", out JsonElement preservedGroup));
        Assert.Equal(group, preservedGroup.GetGuid());
        Assert.Equal(0, preserved.GetProperty("failoverPriority").GetInt32());

        using HttpResponseMessage clearPriority = await client.PatchAsJsonAsync(
            record,
            new { failoverPriority = (int?)null }
        );
        Assert.Equal(HttpStatusCode.NoContent, clearPriority.StatusCode);
        JsonElement unmonitored = await client.GetFromJsonAsync<JsonElement>(record);
        Assert.Equal(group, unmonitored.GetProperty("clientGroupId").GetGuid());
        Assert.False(HasValue(unmonitored, "failoverPriority"));

        using HttpResponseMessage clearGroup = await client.PutAsJsonAsync(
            record,
            new
            {
                name = "@",
                type = "AAAA",
                timeToLiveSeconds = 500,
                data = new { address = "2001:db8::41" },
                clientGroupId = (Guid?)null,
            }
        );
        Assert.Equal(HttpStatusCode.NoContent, clearGroup.StatusCode);
        JsonElement unscoped = await client.GetFromJsonAsync<JsonElement>(record);
        Assert.False(HasValue(unscoped, "clientGroupId"));
    }

    /// <summary>Rejects an assignment the authoritative resolver cannot serve.</summary>
    [Theory]
    [InlineData("Primary", true, "A", "Internet", 1)]
    [InlineData("Secondary", false, "A", "Internet", 1)]
    [InlineData("Primary", false, "A", "Chaos", 1)]
    [InlineData("Primary", false, "TXT", "Internet", 1)]
    [InlineData("Primary", false, "A", "Internet", -1)]
    [InlineData("Primary", false, "A", "Internet", 65536)]
    public async Task Create_WithInvalidAnswerPolicy_ReturnsBadRequest(
        string zoneType,
        bool isDnssecSigned,
        string type,
        string dnsClass,
        int failoverPriority
    )
    {
        using HttpClient client = await SignInAsync();
        string zone = await CreateZoneAsync(client, zoneType, isDnssecSigned);
        object data =
            type == "TXT" ? new { values = new[] { "answer" } } : new { address = "192.0.2.42" };
        using HttpResponseMessage response = await client.PostAsJsonAsync(
            $"{zone}/records",
            new
            {
                name = "@",
                type,
                timeToLiveSeconds = 300,
                data,
                @class = dnsClass,
                failoverPriority,
            }
        );
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        string expectedMessage = failoverPriority is < 0 or > 65535
            ? "Failover priority"
            : "Answer policies";
        Assert.Contains(expectedMessage, await response.Content.ReadAsStringAsync());
    }

    /// <summary>A deleted or disabled group cannot be assigned and its existing scope survives an edit.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Patch_WithUnavailableClientGroup_RejectsAssignmentAndKeepsScope(bool delete)
    {
        using HttpClient client = await SignInAsync();
        string zone = await CreateZoneAsync(client);
        Guid group = await CreateGroupAsync(client);
        string record = await CreateAddressAsync(
            client,
            zone,
            new
            {
                name = "@",
                type = "A",
                timeToLiveSeconds = 300,
                data = new { address = "192.0.2.43" },
                clientGroupId = group,
            }
        );
        string groupPath = $"/api/client-groups/{group}";
        using HttpResponseMessage groupChanged = delete
            ? await client.DeleteAsync(groupPath)
            : await client.PatchAsJsonAsync(groupPath, new { isDisabled = true });
        Assert.Equal(HttpStatusCode.NoContent, groupChanged.StatusCode);

        using HttpResponseMessage edited = await client.PatchAsJsonAsync(
            record,
            new { comments = "Retain the configured scope." }
        );
        Assert.Equal(HttpStatusCode.NoContent, edited.StatusCode);
        JsonElement preserved = await client.GetFromJsonAsync<JsonElement>(record);
        Assert.True(preserved.TryGetProperty("clientGroupId", out JsonElement preservedGroup));
        Assert.Equal(group, preservedGroup.GetGuid());

        string another = await CreateAddressAsync(client, zone);
        using HttpResponseMessage rejected = await client.PatchAsJsonAsync(
            another,
            new { clientGroupId = group }
        );
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        Assert.Contains("clientGroupId", await rejected.Content.ReadAsStringAsync());
    }

    /// <summary>Rejects a malformed GUID or priority and an edit that retains policy on the wrong DNS class.</summary>
    [Fact]
    public async Task Patch_WithInvalidPolicyFields_ReturnsBadRequest()
    {
        using HttpClient client = await SignInAsync();
        string zone = await CreateZoneAsync(client);
        string record = await CreateAddressAsync(
            client,
            zone,
            new
            {
                name = "@",
                type = "A",
                timeToLiveSeconds = 300,
                data = new { address = "192.0.2.44" },
                failoverPriority = 65535,
            }
        );

        object[] invalidPatches =
        [
            new { clientGroupId = "not-a-guid" },
            new { failoverPriority = "2" },
            new { failoverPriority = 1.5 },
            new { failoverPriority = 65536 },
            new { @class = "Chaos" },
        ];
        foreach (object patch in invalidPatches)
        {
            using HttpResponseMessage response = await client.PatchAsJsonAsync(record, patch);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }

        JsonElement saved = await client.GetFromJsonAsync<JsonElement>(record);
        Assert.Equal(65535, saved.GetProperty("failoverPriority").GetInt32());
    }

    /// <summary>Refuses an answer policy while another source owns the address.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Patch_WithNonOperatorAddress_RejectsPolicyAssignment(bool dynamic)
    {
        using HttpClient client = await SignInAsync();
        string zone = await CreateZoneAsync(client);
        string record = await CreateAddressAsync(client, zone);
        Guid recordId = Guid.Parse(record[(record.LastIndexOf('/') + 1)..]);

        // HTTP creates operator-managed rows. Seed the metadata the automated writer sets.
        await using (AsyncServiceScope scope = factory.Services.CreateAsyncScope())
        {
            IRecordRepository repository =
                scope.ServiceProvider.GetRequiredService<IRecordRepository>();
            RecordEntity entity = await repository.GetByIdAsync(recordId);
            if (dynamic)
                entity.DynamicRefreshedUtc = DateTimeOffset.UtcNow;
            else
                entity.ManagedByFeature = RecordManagedByFeatureEnum.Dhcp;
            repository.Update(entity);
            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        }

        using HttpResponseMessage rejected = await client.PatchAsJsonAsync(
            record,
            new { failoverPriority = 1 }
        );
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        JsonElement saved = await client.GetFromJsonAsync<JsonElement>(record);
        Assert.True(HasValue(saved, dynamic ? "dynamicRefreshedUtc" : "managedByFeature"));
        Assert.False(HasValue(saved, "failoverPriority"));
    }

    /// <summary>Zone edits validate the resulting configuration even for disabled policy rows.</summary>
    [Fact]
    public async Task ZoneWrites_WithAnswerPolicy_RejectIncompatibleSettings()
    {
        using HttpClient client = await SignInAsync();
        string zone = await CreateZoneAsync(client);
        string record = await CreateAddressAsync(
            client,
            zone,
            new
            {
                name = "@",
                type = "A",
                timeToLiveSeconds = 300,
                data = new { address = "192.0.2.45" },
                failoverPriority = 1,
                isDisabled = true,
            }
        );
        JsonElement zoneDetail = await client.GetFromJsonAsync<JsonElement>(zone);
        string name = zoneDetail.GetProperty("name").GetString();

        using HttpResponseMessage signed = await client.PatchAsJsonAsync(
            zone,
            new { isDnssecSigned = true }
        );
        Assert.Equal(HttpStatusCode.BadRequest, signed.StatusCode);
        using HttpResponseMessage secondary = await client.PutAsJsonAsync(
            zone,
            new { name, type = "Secondary" }
        );
        Assert.Equal(HttpStatusCode.BadRequest, secondary.StatusCode);

        using HttpResponseMessage clear = await client.PatchAsJsonAsync(
            record,
            new { failoverPriority = (int?)null }
        );
        Assert.Equal(HttpStatusCode.NoContent, clear.StatusCode);
        using HttpResponseMessage signedAfterClear = await client.PatchAsJsonAsync(
            zone,
            new { isDnssecSigned = true }
        );
        Assert.Equal(HttpStatusCode.NoContent, signedAfterClear.StatusCode);
    }

    /// <summary>Concurrent changes cannot leave an address policy in a signed zone.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WritePolicyAndSign_WhenConcurrent_OnlyOneSucceeds(bool create)
    {
        using HttpClient client = await SignInAsync();
        string zone = await CreateZoneAsync(client);
        string record = create ? null : await CreateAddressAsync(client, zone);

        Task<HttpResponseMessage> writePolicy = create
            ? client.PostAsJsonAsync(
                $"{zone}/records",
                new
                {
                    name = "@",
                    type = "A",
                    timeToLiveSeconds = 300,
                    data = new { address = "192.0.2.47" },
                    failoverPriority = 1,
                }
            )
            : client.PatchAsJsonAsync(record, new { failoverPriority = 1 });
        Task<HttpResponseMessage> sign = client.PatchAsJsonAsync(
            zone,
            new { isDnssecSigned = true }
        );
        await Task.WhenAll(writePolicy, sign);
        using HttpResponseMessage policyResult = await writePolicy;
        using HttpResponseMessage signingResult = await sign;

        if (signingResult.StatusCode == HttpStatusCode.NoContent)
            Assert.Equal(HttpStatusCode.BadRequest, policyResult.StatusCode);
        else
        {
            Assert.Equal(HttpStatusCode.BadRequest, signingResult.StatusCode);
            Assert.Equal(
                create ? HttpStatusCode.Created : HttpStatusCode.NoContent,
                policyResult.StatusCode
            );
        }
    }

    /// <summary>The transfer journal must describe the row a concurrent DELETE actually removes.</summary>
    [Fact]
    public async Task Delete_WithConcurrentPolicyClear_JournalsCurrentPublicAddress()
    {
        PausingZoneWriteSerializer serializer = new();
        using WebApplicationFactory<Program> host = factory.CreateSecondHost(builder =>
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IZoneWriteSerializer>();
                services.AddSingleton<IZoneWriteSerializer>(serializer);
            })
        );
        using HttpClient client = await SignInAsync(host);
        string zone = await CreateZoneAsync(client);
        Guid zoneId = Guid.Parse(zone[(zone.LastIndexOf('/') + 1)..]);
        string record = await CreateAddressAsync(
            client,
            zone,
            new
            {
                name = "@",
                type = "A",
                timeToLiveSeconds = 300,
                data = new { address = "192.0.2.48" },
                failoverPriority = 1,
            }
        );
        Guid recordId = Guid.Parse(record[(record.LastIndexOf('/') + 1)..]);

        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(15));
        serializer.PauseNext(zoneId);
        Task<HttpResponseMessage> deleting = client.DeleteAsync(record, timeout.Token);
        try
        {
            await serializer.Paused.WaitAsync(timeout.Token);
            using HttpResponseMessage edited = await client.PatchAsJsonAsync(
                record,
                new { data = new { address = "192.0.2.49" }, failoverPriority = (int?)null },
                timeout.Token
            );
            Assert.Equal(HttpStatusCode.NoContent, edited.StatusCode);
        }
        finally
        {
            serializer.Resume();
        }

        using HttpResponseMessage removed = await deleting;
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        await using AsyncServiceScope scope = host.Services.CreateAsyncScope();
        IZoneChangeJournalRepository journal =
            scope.ServiceProvider.GetRequiredService<IZoneChangeJournalRepository>();
        ZoneChangeJournalEntryEntity deletion = (
            await journal.ListSinceSerialAsync(zoneId, 0)
        ).Last();
        RecordEntity snapshot = Assert.Single(
            Ninlil.Common.Serializer.JsonSerializer.Deserialize<RecordEntity[]>(
                deletion.RemovedRecordsJson
            )
        );
        Assert.Equal(recordId, snapshot.Id);
        Assert.Null(snapshot.FailoverPriority);
        Assert.Contains("192.0.2.49", snapshot.DataJson);
    }

    private static bool HasValue(JsonElement body, string field) =>
        body.TryGetProperty(field, out JsonElement element)
        && element.ValueKind != JsonValueKind.Null;

    private static async Task<string> CreateZoneAsync(
        HttpClient client,
        string type = "Primary",
        bool isDnssecSigned = false
    )
    {
        string name = $"record-view-{Guid.NewGuid():N}.example";
        using HttpResponseMessage created = await client.PostAsJsonAsync(
            "/api/zones",
            new
            {
                name,
                type,
                isDnssecSigned,
            }
        );
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        JsonElement zone = await created.Content.ReadFromJsonAsync<JsonElement>();
        string path = $"/api/zones/{zone.GetProperty("id").GetGuid()}";
        using HttpResponseMessage soa = await client.PostAsJsonAsync(
            $"{path}/records",
            new
            {
                name = "@",
                type = "SOA",
                timeToLiveSeconds = 3600,
                data = new
                {
                    primaryNameServer = $"ns1.{name}",
                    responsiblePersonMailbox = $"admin.{name}",
                    serial = 1,
                    refreshSeconds = 3600,
                    retrySeconds = 600,
                    expireSeconds = 604800,
                    minimumTtlSeconds = 300,
                },
            }
        );
        Assert.Equal(HttpStatusCode.Created, soa.StatusCode);
        return path;
    }

    private static async Task<Guid> CreateGroupAsync(HttpClient client)
    {
        using HttpResponseMessage created = await client.PostAsJsonAsync(
            "/api/client-groups",
            new { name = $"record-view-{Guid.NewGuid():N}" }
        );
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        JsonElement group = await created.Content.ReadFromJsonAsync<JsonElement>();
        return group.GetProperty("id").GetGuid();
    }

    private static async Task<string> CreateAddressAsync(
        HttpClient client,
        string zone,
        object request = null
    )
    {
        using HttpResponseMessage response = await client.PostAsJsonAsync(
            $"{zone}/records",
            request
                ?? new
                {
                    name = "@",
                    type = "A",
                    timeToLiveSeconds = 300,
                    data = new { address = "192.0.2.46" },
                }
        );
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        JsonElement record = await response.Content.ReadFromJsonAsync<JsonElement>();
        return $"{zone}/records/{record.GetProperty("id").GetGuid()}";
    }

    private async Task<HttpClient> SignInAsync(WebApplicationFactory<Program> host = null)
    {
        HttpClient client = (host ?? factory).CreateClient();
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

    /// <summary>
    ///     Delays one write before acquiring the real zone lock so a competing write can finish first.
    /// </summary>
    private sealed class PausingZoneWriteSerializer : IZoneWriteSerializer
    {
        private readonly ZoneWriteSerializer inner = new();
        private readonly TaskCompletionSource paused = new(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        private readonly TaskCompletionSource resume = new(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        private Guid zone;
        private int armed;

        /// <summary>Signals that the armed caller reached the lock acquisition.</summary>
        public Task Paused => paused.Task;

        /// <summary>Arms one acquisition for this zone.</summary>
        public void PauseNext(Guid zoneId)
        {
            zone = zoneId;
            Volatile.Write(ref armed, 1);
        }

        /// <summary>Allows the paused caller to take the real lock.</summary>
        public void Resume() => resume.TrySetResult();

        /// <inheritdoc />
        public async Task<IDisposable> AcquireAsync(
            Guid zoneId,
            CancellationToken stoppingToken = default
        )
        {
            if (
                Volatile.Read(ref armed) == 1
                && zoneId == zone
                && Interlocked.Exchange(ref armed, 0) == 1
            )
            {
                paused.TrySetResult();
                await resume.Task.WaitAsync(stoppingToken);
            }

            return await inner.AcquireAsync(zoneId, stoppingToken);
        }
    }
}
