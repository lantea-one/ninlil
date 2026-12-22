using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Data.EntityFrameworkCore;
using Ninlil.Dns.Data.EntityFrameworkCore.Repository;
using Ninlil.Dns.Server.Cluster.Invite;
using Ninlil.Web.Controllers;
using Ninlil.Web.Models;
using Ninlil.Web.Options;

// Define our namespace.
namespace Ninlil.Web.Tests;

/// <summary>
///     This class covers <see cref="ClusterController" /> over HTTP on the shared in-process host,
///     signed in as the bootstrap administrator. Clustering is off in the shared host; the tests
///     that need it on use <see cref="LiveClusterOptionsScope" />, since a settings write never
///     reaches the live options. They cover the invite's advertised-host check and encoding and
///     the join's invite decoding; a full join or cross-node round trip needs two separately
///     configured processes and is not tested here. The class also covers editing and deleting
///     a peer saved directly through the repository (including that removing a peer removes its
///     linked TSIG key and nothing else), and the dashboard row for this node.
/// </summary>
[Collection(WebTestCollection.Name)]
public class ClusterControllerTests(NinlilDnsWebApplicationFactory factory)
{
    private async Task<HttpClient> CreateAuthenticatedClientAsync()
    {
        HttpClient client = factory.CreateClient();

        HttpResponseMessage loginResponse = await client.PostAsJsonAsync(
            "/api/auth/login",
            new LoginRequest(
                NinlilDnsWebApplicationFactory.AdminUserName,
                NinlilDnsWebApplicationFactory.AdminPassword
            )
        );
        loginResponse.EnsureSuccessStatusCode();

        LoginResponse login = await loginResponse.Content.ReadFromJsonAsync<LoginResponse>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            login.AccessToken
        );

        return client;
    }

    private static HttpRequestMessage PatchRequest(string url, object body) =>
        new(HttpMethod.Patch, url)
        {
            Content = new StringContent(
                JsonSerializer.Serialize(body),
                Encoding.UTF8,
                "application/json"
            ),
        };

    /// <summary>
    ///     The cluster list returns a paged response without including an ID that was never
    ///     registered.
    /// </summary>
    [Fact]
    public async Task List_ReturnsARealPageShapeAndNeverIncludesAFabricatedId()
    {
        // The database is shared with every other test class, so another test may have saved a
        // peer already. The test only checks that the page parses and has no empty identifier.
        HttpClient client = await CreateAuthenticatedClientAsync();

        HttpResponseMessage response = await client.GetAsync("/api/cluster/nodes");
        response.EnsureSuccessStatusCode();

        PagedResult<ClusterNodeDetail> page = await response.Content.ReadFromJsonAsync<
            PagedResult<ClusterNodeDetail>
        >();
        Assert.DoesNotContain(
            page.Items,
            candidate => candidate.Id == Guid.Parse("00000000-0000-0000-0000-000000000000")
        );
    }

    /// <summary>
    ///     Clustering must be enabled before this node can issue an invite.
    /// </summary>
    [Fact]
    public async Task CreateInvite_WhileClusteringIsDisabled_ReturnsBadRequest()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();

        HttpResponseMessage response = await client.PostAsync("/api/cluster/nodes/invite", null);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    /// <summary>
    ///     A node cannot advertise an invite with no host configured, and the error identifies the
    ///     missing setting.
    /// </summary>
    [Fact]
    public async Task CreateInvite_WithNoAdvertisedHostConfigured_ReturnsBadRequest()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();
        using LiveClusterOptionsScope cluster = new(factory, advertisedHost: "");

        HttpResponseMessage response = await client.PostAsync("/api/cluster/nodes/invite", null);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        JsonElement body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains("AdvertisedHost", body.GetProperty("detail").GetString());
    }

    /// <summary>
    ///     This test creates an invite with the default <c>AdvertisedPort</c> of 0 and checks that
    ///     a joining node can decode it, and that it carries the HTTPS port the host listens on.
    /// </summary>
    [Fact]
    public async Task CreateInvite_WithTheDefaultAdvertisedPort_ProducesADecodableInviteForTheHttpsPort()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();
        using LiveClusterOptionsScope cluster = new(factory, advertisedHost: "ninlil-a.example");

        HttpResponseMessage response = await client.PostAsync("/api/cluster/nodes/invite", null);
        response.EnsureSuccessStatusCode();
        ClusterInviteCreateResponse created =
            await response.Content.ReadFromJsonAsync<ClusterInviteCreateResponse>();

        Assert.True(
            ClusterInviteCodec.TryDecode(
                created.InviteCode,
                out ClusterInviteCode invite,
                out string error
            ),
            error
        );
        Assert.Equal("ninlil-a.example", invite.InviterHost);
        Assert.Equal(
            factory.Services.GetRequiredService<WebListenOptions>().HttpsPort,
            invite.InviterPort
        );
    }

    /// <summary>
    ///     Malformed invite text fails decoding and returns a client-facing validation message.
    /// </summary>
    [Fact]
    public async Task Join_WithAGarbageInviteCode_ReturnsBadRequestFromDecoding()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();
        using LiveClusterOptionsScope cluster = new(factory, advertisedHost: "ninlil-b.example");

        HttpResponseMessage response = await client.PostAsJsonAsync(
            "/api/cluster/nodes/join",
            new ClusterJoinRequest("not-a-real-invite-code")
        );

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        JsonElement body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains("invite code", body.GetProperty("detail").GetString());
    }

    /// <summary>
    ///     Patching a manually registered peer updates its name, and deleting it makes its former
    ///     URL return NotFound.
    /// </summary>
    [Fact]
    public async Task PatchThenDelete_OnAManuallyRegisteredPeer_UpdatesThenRemovesIt()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();

        using IServiceScope scope = factory.Services.CreateScope();
        IClusterNodeRepository clusterNodeRepository =
            scope.ServiceProvider.GetRequiredService<IClusterNodeRepository>();
        IUnitOfWork unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

        Ninlil.Dns.Data.Abstractions.Entity.ClusterNodeEntity node = new()
        {
            Id = Guid.NewGuid(),
            Name = "original-name",
            RemoteNodeId = Guid.NewGuid(),
            Host = "192.168.1.50",
            Port = 443,
            TsigKeyName = "cluster-test-key",
            TlsCertificateThumbprint = new string('a', 64),
            CreatedAtUtc = DateTimeOffset.UtcNow,
        };
        await clusterNodeRepository.AddAsync(node);
        await unitOfWork.SaveChangesAsync();

        HttpResponseMessage patchResponse = await client.SendAsync(
            PatchRequest($"/api/cluster/nodes/{node.Id}", new { name = "renamed-peer" })
        );
        patchResponse.EnsureSuccessStatusCode();

        HttpResponseMessage getResponse = await client.GetAsync($"/api/cluster/nodes/{node.Id}");
        getResponse.EnsureSuccessStatusCode();
        ClusterNodeDetail detail = await getResponse.Content.ReadFromJsonAsync<ClusterNodeDetail>();
        Assert.Equal("renamed-peer", detail.Name);

        HttpResponseMessage deleteResponse = await client.DeleteAsync(
            $"/api/cluster/nodes/{node.Id}"
        );
        deleteResponse.EnsureSuccessStatusCode();

        HttpResponseMessage getAfterDeleteResponse = await client.GetAsync(
            $"/api/cluster/nodes/{node.Id}"
        );
        Assert.Equal(HttpStatusCode.NotFound, getAfterDeleteResponse.StatusCode);
    }

    /// <summary>
    ///     Removing a peer deletes its linked key while preserving unrelated keys, including a
    ///     similar name.
    /// </summary>
    [Fact]
    public async Task RemoveNode_RemovesThePeersLinkedKey_AndLeavesOtherKeysAlone()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();

        using IServiceScope scope = factory.Services.CreateScope();
        IClusterNodeRepository clusterNodeRepository =
            scope.ServiceProvider.GetRequiredService<IClusterNodeRepository>();
        ITsigKeyRepository tsigKeyRepository =
            scope.ServiceProvider.GetRequiredService<ITsigKeyRepository>();
        IUnitOfWork unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

        string prefix = $"cluster-{Guid.NewGuid():N}";
        Guid nodeId = Guid.NewGuid();
        await clusterNodeRepository.AddAsync(
            new ClusterNodeEntity
            {
                Id = nodeId,
                Name = "peer-with-key",
                RemoteNodeId = Guid.NewGuid(),
                Host = "192.168.1.51",
                Port = 443,
                TsigKeyName = prefix,
                TlsCertificateThumbprint = new string('a', 64),
                CreatedAtUtc = DateTimeOffset.UtcNow,
            }
        );
        TsigKeyEntity linked = NewKey(prefix, nodeId);
        TsigKeyEntity sameNamePrefix = NewKey($"{prefix}-ops", null);
        await tsigKeyRepository.AddAsync(linked);
        await tsigKeyRepository.AddAsync(sameNamePrefix);

        // A second peer names a key that is not linked to it (an operator's key of that name).
        Guid otherNodeId = Guid.NewGuid();
        await clusterNodeRepository.AddAsync(
            new ClusterNodeEntity
            {
                Id = otherNodeId,
                Name = "peer-with-unlinked-key",
                RemoteNodeId = Guid.NewGuid(),
                Host = "192.168.1.52",
                Port = 443,
                TsigKeyName = sameNamePrefix.Name,
                TlsCertificateThumbprint = new string('b', 64),
                CreatedAtUtc = DateTimeOffset.UtcNow,
            }
        );
        await unitOfWork.SaveChangesAsync();

        (await client.DeleteAsync($"/api/cluster/nodes/{nodeId}")).EnsureSuccessStatusCode();
        (await client.DeleteAsync($"/api/cluster/nodes/{otherNodeId}")).EnsureSuccessStatusCode();

        using IServiceScope checkScope = factory.Services.CreateScope();
        ITsigKeyRepository check =
            checkScope.ServiceProvider.GetRequiredService<ITsigKeyRepository>();
        Assert.Null(await check.FindByNameAsync(prefix));
        Assert.NotNull(await check.FindByNameAsync(sameNamePrefix.Name));

        static TsigKeyEntity NewKey(string name, Guid? clusterNodeId) =>
            new()
            {
                Id = Guid.NewGuid(),
                Name = name,
                AlgorithmName = "hmac-sha256",
                SecretEncrypted = "not-used",
                CreatedAtUtc = DateTimeOffset.UtcNow,
                ClusterNodeId = clusterNodeId,
            };
    }

    /// <summary>
    ///     Deleting a peer through the endpoint removes its pending config backfill request and
    ///     leaves the request of another peer. The host runs on SQLite, where the foreign key
    ///     cascade removes the request, so this covers the relational cascade path end to end. It
    ///     does not guard the controller's own removal; see
    ///     <see cref="RemoveNode_WithAPendingBackfill_RemovesTheRequestExplicitly" />.
    /// </summary>
    [Fact]
    public async Task Delete_OfAPeerWithAPendingBackfill_RemovesTheRequest()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();
        Guid nodeId = Guid.NewGuid();
        Guid otherNodeId = Guid.NewGuid();

        using (IServiceScope scope = factory.Services.CreateScope())
        {
            IClusterNodeRepository nodes =
                scope.ServiceProvider.GetRequiredService<IClusterNodeRepository>();
            IClusterPeerConfigBackfillRepository backfills =
                scope.ServiceProvider.GetRequiredService<IClusterPeerConfigBackfillRepository>();
            foreach (Guid id in new[] { nodeId, otherNodeId })
            {
                await nodes.AddAsync(
                    new ClusterNodeEntity
                    {
                        Id = id,
                        Name = $"backfill-peer-{id:N}",
                        RemoteNodeId = Guid.NewGuid(),
                        Host = "192.168.1.53",
                        Port = 443,
                        TsigKeyName = $"backfill-key-{id:N}",
                        TlsCertificateThumbprint = new string('c', 64),
                        CreatedAtUtc = DateTimeOffset.UtcNow,
                    }
                );
                await backfills.AddAsync(
                    new ClusterPeerConfigBackfillEntity
                    {
                        Id = Guid.NewGuid(),
                        ClusterNodeId = id,
                        RequestedAtUtc = DateTimeOffset.UtcNow,
                        CreatedAtUtc = DateTimeOffset.UtcNow,
                    }
                );
            }
            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        }

        (await client.DeleteAsync($"/api/cluster/nodes/{nodeId}")).EnsureSuccessStatusCode();

        using IServiceScope checkScope = factory.Services.CreateScope();
        IClusterPeerConfigBackfillRepository check =
            checkScope.ServiceProvider.GetRequiredService<IClusterPeerConfigBackfillRepository>();
        Assert.Null(await check.FindByClusterNodeIdAsync(nodeId));
        Assert.NotNull(await check.FindByClusterNodeIdAsync(otherNodeId));

        (await client.DeleteAsync($"/api/cluster/nodes/{otherNodeId}")).EnsureSuccessStatusCode();
    }

    /// <summary>
    ///     This test calls <see cref="ClusterController.RemoveNode" /> directly with a backfill
    ///     repository that records the removals it is asked to stage. MongoDB has no foreign key
    ///     cascade, so the controller must stage the request's removal itself; the SQLite cascade
    ///     would hide a missing call in an end-to-end test.
    /// </summary>
    [Fact]
    public async Task RemoveNode_WithAPendingBackfill_RemovesTheRequestExplicitly()
    {
        Guid nodeId = Guid.NewGuid();
        using IServiceScope scope = factory.Services.CreateScope();
        IServiceProvider services = scope.ServiceProvider;
        NinlilDnsContext context = services.GetRequiredService<NinlilDnsContext>();
        RecordingBackfillRepository backfills = new(context);
        IClusterNodeRepository nodes = services.GetRequiredService<IClusterNodeRepository>();
        IUnitOfWork unitOfWork = services.GetRequiredService<IUnitOfWork>();
        await nodes.AddAsync(
            new ClusterNodeEntity
            {
                Id = nodeId,
                Name = $"explicit-peer-{nodeId:N}",
                RemoteNodeId = Guid.NewGuid(),
                Host = "192.168.1.54",
                Port = 443,
                TsigKeyName = $"explicit-key-{nodeId:N}",
                TlsCertificateThumbprint = new string('d', 64),
                CreatedAtUtc = DateTimeOffset.UtcNow,
            }
        );
        await backfills.AddAsync(
            new ClusterPeerConfigBackfillEntity
            {
                Id = Guid.NewGuid(),
                ClusterNodeId = nodeId,
                RequestedAtUtc = DateTimeOffset.UtcNow,
                CreatedAtUtc = DateTimeOffset.UtcNow,
            }
        );
        await unitOfWork.SaveChangesAsync();

        ClusterController controller = new(
            nodes,
            services.GetRequiredService<ITsigKeyRepository>(),
            backfills,
            unitOfWork,
            null,
            null,
            null,
            null,
            null
        );
        await controller.RemoveNode(nodeId, CancellationToken.None);

        Assert.Equal([nodeId], backfills.Removed);
    }

    /// <summary>
    ///     This class is the EF backfill repository with a record of the entities passed to
    ///     <c>Remove</c>, so <see cref="RemoveNode_WithAPendingBackfill_RemovesTheRequestExplicitly" />
    ///     can see the controller's call even where a foreign key would remove the row anyway.
    /// </summary>
    /// <param name="context">The database context the base repository stages onto.</param>
    private sealed class RecordingBackfillRepository(NinlilDnsContext context)
        : ClusterPeerConfigBackfillRepository(context)
    {
        /// <summary>
        ///     This property contains the peer ids of the requests staged for removal.
        /// </summary>
        public List<Guid> Removed { get; } = [];

        /// <inheritdoc />
        public override void Remove(ClusterPeerConfigBackfillEntity entity)
        {
            Removed.Add(entity.ClusterNodeId);
            base.Remove(entity);
        }
    }

    /// <summary>
    ///     The cluster node list requires a bearer token.
    /// </summary>
    [Fact]
    public async Task ClusterNodesEndpoint_WithoutAToken_ReturnsUnauthorized()
    {
        HttpClient client = factory.CreateClient();

        HttpResponseMessage response = await client.GetAsync("/api/cluster/nodes");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    /// <summary>
    ///     This test checks that the cluster dashboard always includes this node's row
    ///     (<c>isSelf: true</c>, reachable), even with clustering off and no peers. Querying real
    ///     peers is not tested (see the class summary).
    /// </summary>
    [Fact]
    public async Task Stats_AlwaysIncludesARealSelfRow()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();

        HttpResponseMessage response = await client.GetAsync("/api/cluster/nodes/stats");
        response.EnsureSuccessStatusCode();

        List<ClusterAggregateQueryStatsDetail> rows = await response.Content.ReadFromJsonAsync<
            List<ClusterAggregateQueryStatsDetail>
        >();

        Assert.NotNull(rows);
        ClusterAggregateQueryStatsDetail selfRow = Assert.Single(rows, row => row.IsSelf);
        Assert.True(selfRow.Reachable);
        Assert.Null(selfRow.ClusterNodeRegistryId);
        Assert.NotNull(selfRow.QueriesLastHour);
        Assert.NotNull(selfRow.QueriesLast24Hours);
        Assert.NotNull(selfRow.TotalRetainedQueries);
    }

    /// <summary>
    ///     The cluster statistics endpoint requires authentication.
    /// </summary>
    [Fact]
    public async Task StatsEndpoint_WithoutAToken_ReturnsUnauthorized()
    {
        HttpClient client = factory.CreateClient();

        HttpResponseMessage response = await client.GetAsync("/api/cluster/nodes/stats");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }
}
