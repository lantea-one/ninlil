using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Ninlil.Dns.Server.Forwarding;
using Ninlil.Dns.Server.Recursive;
using Ninlil.Web.Models;

// Define our namespace.
namespace Ninlil.Web.Tests;

/// <summary>
///     This class covers the range and type checks of the settings controllers (every
///     <c>*SettingsController</c>, including the eight DHCP sections of
///     <c>DhcpSettingsController</c>), over HTTP on the shared
///     in-process host, signed in as the bootstrap administrator. The first group (cluster,
///     forwarding, client subnet, rate limiting, query logging, DNS cookies, event broker,
///     identity, recursive, transport and web listen) holds fields that reach a timer, a socket or
///     a bucket; the second group holds the remaining DNS-side controllers and the third the DHCP
///     sections, where each gets at least one wrong-JSON-type row.
///     <para>
///         A rejected value must give 400 naming the field, and the runtime settings file
///         (<see cref="NinlilDnsWebApplicationFactory.RuntimeConfigurationFilePath" />) must be
///         byte-for-byte unchanged: a value saved into a real deployment's file stops the service
///         on the next start, and the controllers must refuse it before anything is written. An
///         accepted boundary value gives 200, and the test puts the file back afterwards so the
///         rows do not depend on each other. Each rejected row sits one step outside a boundary
///         that an accepted row sits on.
///     </para>
///     <para>
///         <c>49.17:02:47.294</c> is <c>TimerMaximum</c> (<c>uint.MaxValue - 1</c> milliseconds,
///         the limit of <c>Task.Delay</c>, <c>CancelAfter</c> and <c>PeriodicTimer</c>); the
///         <c>.295</c> row is one millisecond past it.
///     </para>
/// </summary>
[Collection(WebTestCollection.Name)]
public class SettingsRangeCheckTests(NinlilDnsWebApplicationFactory factory)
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

    private static HttpRequestMessage PatchRaw(string url, string rawJson) =>
        new(HttpMethod.Patch, url)
        {
            Content = new StringContent(rawJson, Encoding.UTF8, "application/json"),
        };

    private async Task<string> ReadSettingsFileAsync() =>
        File.Exists(factory.RuntimeConfigurationFilePath)
            ? await File.ReadAllTextAsync(factory.RuntimeConfigurationFilePath)
            : string.Empty;

    /// <summary>
    ///     This method sends a patch that must be rejected and checks the 400, the field name in
    ///     the message and that the settings file did not change.
    /// </summary>
    private async Task AssertRejectedAsync(string url, string body, string fieldName)
    {
        HttpClient client = await CreateAuthenticatedClientAsync();
        string before = await ReadSettingsFileAsync();

        HttpResponseMessage response = await client.SendAsync(PatchRaw(url, body));
        string responseText = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(fieldName, responseText);
        Assert.Equal(before, await ReadSettingsFileAsync());
    }

    /// <summary>
    ///     This method sends a patch that must be accepted, then puts the settings file back as it
    ///     was.
    /// </summary>
    private async Task AssertAcceptedAsync(string url, string body)
    {
        HttpClient client = await CreateAuthenticatedClientAsync();
        bool existed = File.Exists(factory.RuntimeConfigurationFilePath);
        string before = await ReadSettingsFileAsync();

        try
        {
            HttpResponseMessage response = await client.SendAsync(PatchRaw(url, body));

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
        finally
        {
            if (existed)
                await File.WriteAllTextAsync(factory.RuntimeConfigurationFilePath, before);
            else if (File.Exists(factory.RuntimeConfigurationFilePath))
                File.Delete(factory.RuntimeConfigurationFilePath);
        }
    }

    private const string Cluster = "/api/cluster-settings";
    private const string Forwarding = "/api/forwarding-settings";
    private const string ClientSubnet = "/api/client-subnet-settings";
    private const string RateLimiting = "/api/rate-limiting-settings";
    private const string QueryLogging = "/api/query-logging-settings";
    private const string DnsCookies = "/api/dns-cookie-settings";
    private const string EventBroker = "/api/event-broker-settings";
    private const string Identity = "/api/identity-settings";
    private const string Recursive = "/api/recursive-settings";
    private const string Plain = "/api/transport-settings/plain";
    private const string DnsOverTls = "/api/transport-settings/dns-over-tls";
    private const string DnsOverHttps = "/api/transport-settings/dns-over-https";
    private const string DnsOverQuic = "/api/transport-settings/dns-over-quic";
    private const string DnsCrypt = "/api/transport-settings/dnscrypt";
    private const string WebListen = "/api/web-listen-settings";

    /// <summary>
    ///     Rejects invalid values including <c>heartbeatInterval</c>, <c>heartbeatTimeout</c>,
    ///     <c>addressReconcileInterval</c> in the cluster settings and preserves the runtime
    ///     configuration.
    /// </summary>
    [Theory]
    [InlineData(Cluster, "{\"heartbeatInterval\":\"00:00:00\"}", "heartbeatInterval")]
    [InlineData(Cluster, "{\"heartbeatInterval\":\"-00:00:01\"}", "heartbeatInterval")]
    [InlineData(Cluster, "{\"heartbeatInterval\":\"00:00:00.999\"}", "heartbeatInterval")]
    [InlineData(Cluster, "{\"heartbeatInterval\":\"1.00:00:01\"}", "heartbeatInterval")]
    [InlineData(Cluster, "{\"heartbeatInterval\":30}", "heartbeatInterval")]
    [InlineData(Cluster, "{\"heartbeatTimeout\":\"00:00:00\"}", "heartbeatTimeout")]
    [InlineData(Cluster, "{\"heartbeatTimeout\":\"-00:00:10\"}", "heartbeatTimeout")]
    [InlineData(Cluster, "{\"heartbeatTimeout\":\"00:05:01\"}", "heartbeatTimeout")]
    [InlineData(Cluster, "{\"addressReconcileInterval\":\"00:00:00\"}", "addressReconcileInterval")]
    [InlineData(
        Cluster,
        "{\"addressReconcileInterval\":\"49.17:02:47.295\"}",
        "addressReconcileInterval"
    )]
    [InlineData(Cluster, "{\"missedHeartbeatThreshold\":0}", "missedHeartbeatThreshold")]
    [InlineData(Cluster, "{\"advertisedPort\":65536}", "advertisedPort")]
    [InlineData(Cluster, "{\"advertisedPort\":\"80\"}", "advertisedPort")]
    [InlineData(Cluster, "{\"enable\":\"true\"}", "enable")]
    public async Task Patch_OnClusterSettingsWithAnInvalidValue_ReturnsBadRequestAndWritesNothing(
        string url,
        string body,
        string fieldName
    ) => await AssertRejectedAsync(url, body, fieldName);

    /// <summary>
    ///     Accepts supported values including <c>heartbeatInterval</c>, <c>heartbeatTimeout</c>,
    ///     <c>addressReconcileInterval</c> in the cluster settings.
    /// </summary>
    [Theory]
    [InlineData(Cluster, "{\"heartbeatInterval\":\"00:00:01\"}")]
    [InlineData(Cluster, "{\"heartbeatInterval\":\"1.00:00:00\"}")]
    [InlineData(Cluster, "{\"heartbeatTimeout\":\"00:00:01\"}")]
    [InlineData(Cluster, "{\"heartbeatTimeout\":\"00:05:00\"}")]
    [InlineData(Cluster, "{\"addressReconcileInterval\":\"49.17:02:47.294\"}")]
    [InlineData(Cluster, "{\"advertisedPort\":0}")]
    [InlineData(Cluster, "{\"advertisedPort\":65535}")]
    public async Task Patch_OnClusterSettingsAtABoundary_IsAccepted(string url, string body) =>
        await AssertAcceptedAsync(url, body);

    /// <summary>Both caches expose zero overrides. Only the forwarding cache can persist.</summary>
    [Theory]
    [InlineData(Forwarding)]
    [InlineData(Recursive)]
    public async Task Get_CacheLifetimeDefaults_LeavesBothBoundsUnset(string url)
    {
        HttpClient client = await CreateAuthenticatedClientAsync();
        JsonObject detail = await client.GetFromJsonAsync<JsonObject>(url);
        Assert.Equal("00:00:00", detail["minimumCacheTimeToLive"].GetValue<string>());
        Assert.Equal("00:00:00", detail["maximumCacheTimeToLive"].GetValue<string>());
        if (url == Forwarding)
            Assert.False(detail["persistCache"].GetValue<bool>());
        else
            Assert.False(detail.ContainsKey("persistCache"));
    }

    /// <summary>The two endpoints write to their respective sections and apply changes live.</summary>
    [Theory]
    [InlineData(Forwarding, "Forwarding")]
    [InlineData(Recursive, "Recursive")]
    public async Task Patch_CacheLifetimes_WritesOnlyTheSelectedCacheSettings(
        string url,
        string section
    )
    {
        HttpClient client = await CreateAuthenticatedClientAsync();
        string path = factory.RuntimeConfigurationFilePath;
        bool existed = File.Exists(path);
        string before = await ReadSettingsFileAsync();
        try
        {
            string body =
                url == Forwarding
                    ? """{"minimumCacheTimeToLive":"00:00:05","maximumCacheTimeToLive":"7.00:00:00","persistCache":true}"""
                    : """{"minimumCacheTimeToLive":"00:00:05","maximumCacheTimeToLive":"7.00:00:00"}""";
            HttpResponseMessage response = await client.SendAsync(PatchRaw(url, body));
            response.EnsureSuccessStatusCode();
            RuntimeSettingsWriteResult result =
                await response.Content.ReadFromJsonAsync<RuntimeSettingsWriteResult>();
            Assert.Equal(RuntimeSettingsWriteResult.HotReloadedNote, result.Note);

            JsonNode saved = JsonNode.Parse(await ReadSettingsFileAsync())["DnsServer"][section];
            Assert.Equal("00:00:05", saved["MinimumCacheTimeToLive"].GetValue<string>());
            Assert.Equal("7.00:00:00", saved["MaximumCacheTimeToLive"].GetValue<string>());
            if (url == Forwarding)
                Assert.True(saved["PersistCache"].GetValue<bool>());
        }
        finally
        {
            if (existed)
                await File.WriteAllTextAsync(path, before);
            else if (File.Exists(path))
                File.Delete(path);
        }
    }

    /// <summary>A partial update must respect the omitted bound in the live configuration.</summary>
    [Fact]
    public async Task Patch_CacheLifetimeConflictingWithLiveBound_RejectsWithoutWriting()
    {
        // The shared host does not load its temporary runtime file. Supply the other bound
        // on the live options instance just for this serial test.
        ForwardingOptions forwarding = factory
            .Services.GetRequiredService<IOptionsMonitor<ForwardingOptions>>()
            .CurrentValue;
        RecursiveServerOptions recursive = factory
            .Services.GetRequiredService<IOptionsMonitor<RecursiveServerOptions>>()
            .CurrentValue;
        TimeSpan oldMaximum = forwarding.MaximumCacheTimeToLive;
        TimeSpan oldMinimum = recursive.MinimumCacheTimeToLive;
        try
        {
            forwarding.MaximumCacheTimeToLive = TimeSpan.FromMinutes(1);
            recursive.MinimumCacheTimeToLive = TimeSpan.FromMinutes(1);
            await AssertRejectedAsync(
                Forwarding,
                """{"minimumCacheTimeToLive":"00:01:01"}""",
                "minimumCacheTimeToLive"
            );
            await AssertRejectedAsync(
                Recursive,
                """{"maximumCacheTimeToLive":"00:00:59"}""",
                "maximumCacheTimeToLive"
            );
            await AssertAcceptedAsync(Recursive, """{"maximumCacheTimeToLive":"00:00:00"}""");
        }
        finally
        {
            forwarding.MaximumCacheTimeToLive = oldMaximum;
            recursive.MinimumCacheTimeToLive = oldMinimum;
        }
    }

    /// <summary>TTL limits must be ordered whole seconds within a week.</summary>
    [Theory]
    [InlineData(Forwarding, """{"minimumCacheTimeToLive":"-00:00:01"}""", "minimumCacheTimeToLive")]
    [InlineData(
        Forwarding,
        """{"maximumCacheTimeToLive":"7.00:00:01"}""",
        "maximumCacheTimeToLive"
    )]
    [InlineData(
        Forwarding,
        """{"minimumCacheTimeToLive":"00:00:00.01"}""",
        "minimumCacheTimeToLive"
    )]
    [InlineData(Forwarding, """{"persistCache":"true"}""", "persistCache")]
    [InlineData(Recursive, """{"minimumCacheTimeToLive":30}""", "minimumCacheTimeToLive")]
    [InlineData(
        Recursive,
        """{"maximumCacheTimeToLive":"00:00:01.0000001"}""",
        "maximumCacheTimeToLive"
    )]
    [InlineData(
        Recursive,
        """{"minimumCacheTimeToLive":"00:00:31","maximumCacheTimeToLive":"00:00:30"}""",
        "maximumCacheTimeToLive"
    )]
    public async Task Patch_InvalidCacheLifetimeSettings_ReturnsBadRequestAndWritesNothing(
        string url,
        string body,
        string field
    ) => await AssertRejectedAsync(url, body, field);

    /// <summary>Zero disables a bound and two nonzero bounds can coincide.</summary>
    [Theory]
    [InlineData(
        Forwarding,
        """{"minimumCacheTimeToLive":"7.00:00:00","maximumCacheTimeToLive":"00:00:00"}"""
    )]
    [InlineData(
        Recursive,
        """{"minimumCacheTimeToLive":"7.00:00:00","maximumCacheTimeToLive":"7.00:00:00"}"""
    )]
    public async Task Patch_CacheLifetimeAtBoundary_IsAccepted(string url, string body) =>
        await AssertAcceptedAsync(url, body);

    /// <summary>
    ///     Rejects invalid values including <c>healthCheckInterval</c>,
    ///     <c>perForwarderTimeout</c>, <c>maxCacheEntries</c> in the forwarding settings and
    ///     preserves the runtime configuration.
    /// </summary>
    [Theory]
    [InlineData(Forwarding, "{\"healthCheckInterval\":\"-00:00:05\"}", "healthCheckInterval")]
    [InlineData(Forwarding, "{\"healthCheckInterval\":\"00:00:00\"}", "healthCheckInterval")]
    [InlineData(Forwarding, "{\"healthCheckInterval\":\"00:00:00.999\"}", "healthCheckInterval")]
    [InlineData(Forwarding, "{\"healthCheckInterval\":\"1.00:00:01\"}", "healthCheckInterval")]
    [InlineData(Forwarding, "{\"healthCheckInterval\":true}", "healthCheckInterval")]
    [InlineData(Forwarding, "{\"perForwarderTimeout\":\"00:00:00\"}", "perForwarderTimeout")]
    [InlineData(Forwarding, "{\"perForwarderTimeout\":\"-00:00:03\"}", "perForwarderTimeout")]
    [InlineData(Forwarding, "{\"perForwarderTimeout\":\"00:00:00.099\"}", "perForwarderTimeout")]
    [InlineData(Forwarding, "{\"perForwarderTimeout\":\"00:01:00.001\"}", "perForwarderTimeout")]
    [InlineData(Forwarding, "{\"maxCacheEntries\":0}", "maxCacheEntries")]
    [InlineData(Forwarding, "{\"failoverStrategy\":\"Nope\"}", "failoverStrategy")]
    [InlineData(Forwarding, "{\"enableCache\":\"yes\"}", "enableCache")]
    public async Task Patch_OnForwardingSettingsWithAnInvalidValue_ReturnsBadRequestAndWritesNothing(
        string url,
        string body,
        string fieldName
    ) => await AssertRejectedAsync(url, body, fieldName);

    /// <summary>
    ///     Accepts supported values for <c>healthCheckInterval</c>, <c>perForwarderTimeout</c> in
    ///     the forwarding settings.
    /// </summary>
    [Theory]
    [InlineData(Forwarding, "{\"healthCheckInterval\":\"00:00:01\"}")]
    [InlineData(Forwarding, "{\"healthCheckInterval\":\"1.00:00:00\"}")]
    [InlineData(Forwarding, "{\"perForwarderTimeout\":\"00:00:00.100\"}")]
    [InlineData(Forwarding, "{\"perForwarderTimeout\":\"00:01:00\"}")]
    public async Task Patch_OnForwardingSettingsAtABoundary_IsAccepted(string url, string body) =>
        await AssertAcceptedAsync(url, body);

    /// <summary>
    ///     Rejects invalid values including <c>sourcePrefixLengthIPv4</c>,
    ///     <c>sourcePrefixLengthIPv6</c>, <c>overrideAddress</c> in the client subnet settings
    ///     and preserves the runtime configuration.
    /// </summary>
    [Theory]
    [InlineData(ClientSubnet, "{\"sourcePrefixLengthIPv4\":33}", "sourcePrefixLengthIPv4")]
    [InlineData(ClientSubnet, "{\"sourcePrefixLengthIPv4\":300}", "sourcePrefixLengthIPv4")]
    [InlineData(ClientSubnet, "{\"sourcePrefixLengthIPv4\":-1}", "sourcePrefixLengthIPv4")]
    [InlineData(ClientSubnet, "{\"sourcePrefixLengthIPv4\":\"24\"}", "sourcePrefixLengthIPv4")]
    [InlineData(ClientSubnet, "{\"sourcePrefixLengthIPv6\":129}", "sourcePrefixLengthIPv6")]
    [InlineData(ClientSubnet, "{\"sourcePrefixLengthIPv6\":300}", "sourcePrefixLengthIPv6")]
    [InlineData(ClientSubnet, "{\"overrideAddress\":5}", "overrideAddress")]
    [InlineData(ClientSubnet, "{\"enable\":1}", "enable")]
    public async Task Patch_OnClientSubnetSettingsWithAnInvalidValue_ReturnsBadRequestAndWritesNothing(
        string url,
        string body,
        string fieldName
    ) => await AssertRejectedAsync(url, body, fieldName);

    /// <summary>
    ///     Accepts supported values for <c>sourcePrefixLengthIPv4</c>,
    ///     <c>sourcePrefixLengthIPv6</c> in the client subnet settings.
    /// </summary>
    [Theory]
    [InlineData(ClientSubnet, "{\"sourcePrefixLengthIPv4\":0}")]
    [InlineData(ClientSubnet, "{\"sourcePrefixLengthIPv4\":32}")]
    [InlineData(ClientSubnet, "{\"sourcePrefixLengthIPv6\":0}")]
    [InlineData(ClientSubnet, "{\"sourcePrefixLengthIPv6\":128}")]
    public async Task Patch_OnClientSubnetSettingsAtABoundary_IsAccepted(string url, string body) =>
        await AssertAcceptedAsync(url, body);

    /// <summary>
    ///     Rejects invalid values including <c>subnetPrefixLengthIPv4</c>,
    ///     <c>subnetPrefixLengthIPv6</c>, <c>subnetBypassCidrs</c> in the rate limiting settings
    ///     and preserves the runtime configuration.
    /// </summary>
    [Theory]
    [InlineData(RateLimiting, "{\"subnetPrefixLengthIPv4\":0}", "subnetPrefixLengthIPv4")]
    [InlineData(RateLimiting, "{\"subnetPrefixLengthIPv4\":33}", "subnetPrefixLengthIPv4")]
    [InlineData(RateLimiting, "{\"subnetPrefixLengthIPv6\":0}", "subnetPrefixLengthIPv6")]
    [InlineData(RateLimiting, "{\"subnetPrefixLengthIPv6\":129}", "subnetPrefixLengthIPv6")]
    [InlineData(RateLimiting, "{\"subnetBypassCidrs\":[\"10.0.0.1/8\"]}", "10.0.0.1/8")]
    [InlineData(RateLimiting, "{\"subnetBypassCidrs\":[\"2001:db8::1/32\"]}", "2001:db8::1/32")]
    [InlineData(RateLimiting, "{\"subnetBypassCidrs\":[\"nonsense\"]}", "nonsense")]
    [InlineData(RateLimiting, "{\"subnetBypassCidrs\":[\"10.0.0.0/8\",\"bad\"]}", "bad")]
    [InlineData(RateLimiting, "{\"subnetBypassCidrs\":[5]}", "subnetBypassCidrs")]
    [InlineData(RateLimiting, "{\"subnetBypassCidrs\":\"10.0.0.0/8\"}", "subnetBypassCidrs")]
    [InlineData(RateLimiting, "{\"cleanupInterval\":\"-00:01:00\"}", "cleanupInterval")]
    [InlineData(RateLimiting, "{\"cleanupInterval\":\"00:00:00\"}", "cleanupInterval")]
    [InlineData(RateLimiting, "{\"cleanupInterval\":\"49.17:02:47.295\"}", "cleanupInterval")]
    [InlineData(RateLimiting, "{\"trackedClientExpiry\":\"-00:05:00\"}", "trackedClientExpiry")]
    [InlineData(RateLimiting, "{\"trackedClientExpiry\":\"00:00:00\"}", "trackedClientExpiry")]
    [InlineData(RateLimiting, "{\"subnetSampleWindow\":\"00:00:00\"}", "subnetSampleWindow")]
    [InlineData(RateLimiting, "{\"subnetSampleWindow\":\"49.17:02:47.295\"}", "subnetSampleWindow")]
    [InlineData(RateLimiting, "{\"queriesPerSecond\":0}", "queriesPerSecond")]
    [InlineData(RateLimiting, "{\"queriesPerSecond\":\"20\"}", "queriesPerSecond")]
    [InlineData(RateLimiting, "{\"burstSize\":0}", "burstSize")]
    [InlineData(RateLimiting, "{\"maxTrackedClients\":0}", "maxTrackedClients")]
    [InlineData(RateLimiting, "{\"subnetUdpQueryLimit\":0}", "subnetUdpQueryLimit")]
    [InlineData(RateLimiting, "{\"subnetTcpQueryLimit\":0}", "subnetTcpQueryLimit")]
    [InlineData(RateLimiting, "{\"subnetTruncatePercentage\":100.5}", "subnetTruncatePercentage")]
    [InlineData(RateLimiting, "{\"subnetTruncatePercentage\":-1}", "subnetTruncatePercentage")]
    public async Task Patch_OnRateLimitingSettingsWithAnInvalidValue_ReturnsBadRequestAndWritesNothing(
        string url,
        string body,
        string fieldName
    ) => await AssertRejectedAsync(url, body, fieldName);

    /// <summary>
    ///     Accepts supported values including <c>subnetPrefixLengthIPv4</c>,
    ///     <c>subnetPrefixLengthIPv6</c>, <c>subnetBypassCidrs</c> in the rate limiting settings.
    /// </summary>
    [Theory]
    [InlineData(RateLimiting, "{\"subnetPrefixLengthIPv4\":1}")]
    [InlineData(RateLimiting, "{\"subnetPrefixLengthIPv4\":32}")]
    [InlineData(RateLimiting, "{\"subnetPrefixLengthIPv6\":1}")]
    [InlineData(RateLimiting, "{\"subnetPrefixLengthIPv6\":128}")]
    [InlineData(RateLimiting, "{\"subnetBypassCidrs\":[\"10.0.0.0/8\",\"2001:db8::/32\"]}")]
    [InlineData(RateLimiting, "{\"subnetBypassCidrs\":[]}")]
    [InlineData(RateLimiting, "{\"cleanupInterval\":\"49.17:02:47.294\"}")]
    [InlineData(RateLimiting, "{\"cleanupInterval\":\"00:00:00.001\"}")]
    [InlineData(RateLimiting, "{\"queriesPerSecond\":2.5,\"burstSize\":1}")]
    [InlineData(RateLimiting, "{\"subnetTruncatePercentage\":0}")]
    [InlineData(RateLimiting, "{\"subnetTruncatePercentage\":100}")]
    public async Task Patch_OnRateLimitingSettingsAtABoundary_IsAccepted(string url, string body) =>
        await AssertAcceptedAsync(url, body);

    /// <summary>
    ///     Rejects invalid values including <c>cleanupInterval</c>, <c>retentionPeriod</c>,
    ///     <c>maxRetainedEntries</c> in the query logging settings and preserves the runtime
    ///     configuration.
    /// </summary>
    [Theory]
    [InlineData(QueryLogging, "{\"cleanupInterval\":\"-00:01:00\"}", "cleanupInterval")]
    [InlineData(QueryLogging, "{\"cleanupInterval\":\"00:00:00\"}", "cleanupInterval")]
    [InlineData(QueryLogging, "{\"cleanupInterval\":\"49.17:02:47.295\"}", "cleanupInterval")]
    [InlineData(QueryLogging, "{\"cleanupInterval\":60}", "cleanupInterval")]
    [InlineData(QueryLogging, "{\"retentionPeriod\":\"-1.00:00:00\"}", "retentionPeriod")]
    [InlineData(QueryLogging, "{\"retentionPeriod\":\"36501.00:00:00\"}", "retentionPeriod")]
    [InlineData(QueryLogging, "{\"maxRetainedEntries\":-1}", "maxRetainedEntries")]
    [InlineData(QueryLogging, "{\"maxRetainedEntries\":1.5}", "maxRetainedEntries")]
    [InlineData(QueryLogging, "{\"privacyLevel\":5}", "privacyLevel")]
    [InlineData(QueryLogging, "{\"enable\":null}", "enable")]
    public async Task Patch_OnQueryLoggingSettingsWithAnInvalidValue_ReturnsBadRequestAndWritesNothing(
        string url,
        string body,
        string fieldName
    ) => await AssertRejectedAsync(url, body, fieldName);

    /// <summary>
    ///     Accepts supported values for <c>cleanupInterval</c>, <c>retentionPeriod</c>,
    ///     <c>maxRetainedEntries</c> in the query logging settings.
    /// </summary>
    [Theory]
    [InlineData(QueryLogging, "{\"cleanupInterval\":\"49.17:02:47.294\"}")]
    [InlineData(QueryLogging, "{\"cleanupInterval\":\"00:00:00.001\"}")]
    [InlineData(QueryLogging, "{\"retentionPeriod\":\"00:00:00\"}")]
    [InlineData(QueryLogging, "{\"retentionPeriod\":\"36500.00:00:00\"}")]
    [InlineData(QueryLogging, "{\"maxRetainedEntries\":0}")]
    public async Task Patch_OnQueryLoggingSettingsAtABoundary_IsAccepted(string url, string body) =>
        await AssertAcceptedAsync(url, body);

    /// <summary>
    ///     Rejects invalid values for <c>secretRotationInterval</c>, <c>enable</c>,
    ///     <c>require</c> in the DNS cookie settings and preserves the runtime configuration.
    /// </summary>
    [Theory]
    [InlineData(DnsCookies, "{\"secretRotationInterval\":\"00:00:59\"}", "secretRotationInterval")]
    [InlineData(DnsCookies, "{\"secretRotationInterval\":\"-00:01:00\"}", "secretRotationInterval")]
    [InlineData(DnsCookies, "{\"secretRotationInterval\":\"00:00:00\"}", "secretRotationInterval")]
    [InlineData(
        DnsCookies,
        "{\"secretRotationInterval\":\"49.17:02:47.295\"}",
        "secretRotationInterval"
    )]
    [InlineData(DnsCookies, "{\"secretRotationInterval\":1}", "secretRotationInterval")]
    [InlineData(DnsCookies, "{\"enable\":\"true\"}", "enable")]
    [InlineData(DnsCookies, "{\"require\":0}", "require")]
    public async Task Patch_OnDnsCookieSettingsWithAnInvalidValue_ReturnsBadRequestAndWritesNothing(
        string url,
        string body,
        string fieldName
    ) => await AssertRejectedAsync(url, body, fieldName);

    /// <summary>
    ///     Accepts supported values for <c>secretRotationInterval</c> in the DNS cookie settings.
    /// </summary>
    [Theory]
    [InlineData(DnsCookies, "{\"secretRotationInterval\":\"00:01:00\"}")]
    [InlineData(DnsCookies, "{\"secretRotationInterval\":\"49.17:02:47.294\"}")]
    public async Task Patch_OnDnsCookieSettingsAtABoundary_IsAccepted(string url, string body) =>
        await AssertAcceptedAsync(url, body);

    /// <summary>
    ///     Rejects invalid values including <c>rabbitMq</c>, <c>initialReconnectDelay</c>,
    ///     <c>maxReconnectDelay</c> in the event broker settings and preserves the runtime
    ///     configuration.
    /// </summary>
    [Theory]
    [InlineData(
        EventBroker,
        "{\"rabbitMq\":{\"initialReconnectDelay\":\"00:00:00\"}}",
        "rabbitMq.initialReconnectDelay"
    )]
    [InlineData(
        EventBroker,
        "{\"rabbitMq\":{\"initialReconnectDelay\":\"-00:00:01\"}}",
        "rabbitMq.initialReconnectDelay"
    )]
    [InlineData(
        EventBroker,
        "{\"rabbitMq\":{\"maxReconnectDelay\":\"49.17:02:47.295\"}}",
        "rabbitMq.maxReconnectDelay"
    )]
    [InlineData(
        EventBroker,
        "{\"rabbitMq\":{\"initialReconnectDelay\":\"00:01:00\",\"maxReconnectDelay\":\"00:00:10\"}}",
        "rabbitMq.maxReconnectDelay"
    )]
    [InlineData(EventBroker, "{\"rabbitMq\":{\"port\":0}}", "rabbitMq.port")]
    [InlineData(EventBroker, "{\"rabbitMq\":{\"port\":65536}}", "rabbitMq.port")]
    [InlineData(EventBroker, "{\"rabbitMq\":{\"hostName\":5}}", "rabbitMq.hostName")]
    [InlineData(EventBroker, "{\"rabbitMq\":5}", "rabbitMq")]
    [InlineData(
        EventBroker,
        "{\"activeMq\":{\"publishTimeout\":\"00:00:00\"}}",
        "activeMq.publishTimeout"
    )]
    [InlineData(
        EventBroker,
        "{\"activeMq\":{\"publishTimeout\":\"-00:00:05\"}}",
        "activeMq.publishTimeout"
    )]
    [InlineData(
        EventBroker,
        "{\"activeMq\":{\"initialReconnectDelay\":\"00:00:00\"}}",
        "activeMq.initialReconnectDelay"
    )]
    [InlineData(EventBroker, "{\"activeMq\":{\"port\":\"61613\"}}", "activeMq.port")]
    [InlineData(EventBroker, "{\"transport\":\"Bogus\"}", "transport")]
    public async Task Patch_OnEventBrokerSettingsWithAnInvalidValue_ReturnsBadRequestAndWritesNothing(
        string url,
        string body,
        string fieldName
    ) => await AssertRejectedAsync(url, body, fieldName);

    /// <summary>
    ///     Accepts supported values including <c>rabbitMq</c>, <c>initialReconnectDelay</c>,
    ///     <c>maxReconnectDelay</c> in the event broker settings.
    /// </summary>
    [Theory]
    [InlineData(EventBroker, "{\"rabbitMq\":{\"initialReconnectDelay\":\"00:00:00.001\"}}")]
    [InlineData(EventBroker, "{\"rabbitMq\":{\"maxReconnectDelay\":\"49.17:02:47.294\"}}")]
    [InlineData(
        EventBroker,
        "{\"rabbitMq\":{\"initialReconnectDelay\":\"00:00:10\",\"maxReconnectDelay\":\"00:00:10\"}}"
    )]
    [InlineData(EventBroker, "{\"rabbitMq\":{\"port\":1}}")]
    [InlineData(EventBroker, "{\"rabbitMq\":{\"port\":65535}}")]
    [InlineData(EventBroker, "{\"activeMq\":{\"publishTimeout\":\"00:00:00.001\"}}")]
    public async Task Patch_OnEventBrokerSettingsAtABoundary_IsAccepted(string url, string body) =>
        await AssertAcceptedAsync(url, body);

    /// <summary>
    ///     Invalid password rules leave the runtime configuration unchanged.
    /// </summary>
    [Theory]
    [InlineData(Identity, "{\"requiredLength\":0}", "requiredLength")]
    [InlineData(Identity, "{\"requiredLength\":129}", "requiredLength")]
    [InlineData(Identity, "{\"requiredUniqueChars\":65}", "requiredUniqueChars")]
    [InlineData(Identity, "{\"requiredUniqueChars\":0}", "requiredUniqueChars")]
    [InlineData(
        Identity,
        "{\"requiredLength\":5,\"requiredUniqueChars\":6}",
        "requiredUniqueChars"
    )]
    [InlineData(Identity, "{\"requiredUniqueChars\":64}", "requiredLength")]
    [InlineData(Identity, "{\"requireDigit\":\"yes\"}", "requireDigit")]
    public async Task Patch_OnIdentitySettingsWithAnInvalidValue_ReturnsBadRequestAndWritesNothing(
        string url,
        string body,
        string fieldName
    ) => await AssertRejectedAsync(url, body, fieldName);

    /// <summary>
    ///     The identity settings accept password rules at their boundaries.
    /// </summary>
    [Theory]
    [InlineData(Identity, "{\"requiredLength\":128}")]
    [InlineData(Identity, "{\"requiredLength\":128,\"requiredUniqueChars\":64}")]
    [InlineData(Identity, "{\"requiredLength\":1,\"requiredUniqueChars\":1}")]
    public async Task Patch_OnIdentitySettingsAtABoundary_IsAccepted(string url, string body) =>
        await AssertAcceptedAsync(url, body);

    /// <summary>
    ///     Rejects a password length below the effective minimum number of unique characters and leaves
    ///     configuration unchanged.
    /// </summary>
    [Fact]
    public async Task Patch_OnIdentitySettingsWithALengthBelowTheLiveUniqueChars_ReturnsBadRequestAndWritesNothing()
    {
        // The runtime settings file is not a configuration source of the test host, so the live
        // policy is set on the cached options instance (see LiveClusterOptionsScope) and put back
        // afterwards. The tests in the collection run one at a time.
        PasswordOptions live = factory
            .Services.GetRequiredService<IOptionsMonitor<IdentityOptions>>()
            .CurrentValue.Password;
        int previousLength = live.RequiredLength;
        int previousUnique = live.RequiredUniqueChars;

        try
        {
            live.RequiredLength = 24;
            live.RequiredUniqueChars = 20;

            await AssertRejectedAsync(Identity, "{\"requiredLength\":10}", "requiredLength");
        }
        finally
        {
            live.RequiredLength = previousLength;
            live.RequiredUniqueChars = previousUnique;
        }
    }

    /// <summary>
    ///     Rejects invalid values including <c>upstreamQueryTimeout</c>,
    ///     <c>overallQueryTimeout</c>, <c>trustAnchorRefreshInterval</c> in the recursive
    ///     settings and preserves the runtime configuration.
    /// </summary>
    [Theory]
    [InlineData(Recursive, "{\"upstreamQueryTimeout\":\"00:00:00\"}", "upstreamQueryTimeout")]
    [InlineData(Recursive, "{\"upstreamQueryTimeout\":\"-00:00:03\"}", "upstreamQueryTimeout")]
    [InlineData(Recursive, "{\"upstreamQueryTimeout\":\"00:00:00.099\"}", "upstreamQueryTimeout")]
    [InlineData(Recursive, "{\"upstreamQueryTimeout\":\"00:01:00.001\"}", "upstreamQueryTimeout")]
    [InlineData(Recursive, "{\"overallQueryTimeout\":\"00:00:00\"}", "overallQueryTimeout")]
    [InlineData(Recursive, "{\"overallQueryTimeout\":\"00:05:01\"}", "overallQueryTimeout")]
    [InlineData(
        Recursive,
        "{\"upstreamQueryTimeout\":\"00:00:30\",\"overallQueryTimeout\":\"00:00:10\"}",
        "overallQueryTimeout"
    )]
    [InlineData(
        Recursive,
        "{\"trustAnchorRefreshInterval\":\"00:00:00\"}",
        "trustAnchorRefreshInterval"
    )]
    [InlineData(
        Recursive,
        "{\"trustAnchorRefreshInterval\":\"49.17:02:47.295\"}",
        "trustAnchorRefreshInterval"
    )]
    [InlineData(
        Recursive,
        "{\"trustAnchorHoldDownDuration\":\"-1.00:00:00\"}",
        "trustAnchorHoldDownDuration"
    )]
    [InlineData(
        Recursive,
        "{\"trustAnchorRemoveHoldDownDuration\":\"-1.00:00:00\"}",
        "trustAnchorRemoveHoldDownDuration"
    )]
    [InlineData(Recursive, "{\"maxStaleServeAge\":\"-00:00:01\"}", "maxStaleServeAge")]
    [InlineData(Recursive, "{\"maxStaleServeAge\":\"36501.00:00:00\"}", "maxStaleServeAge")]
    [InlineData(Recursive, "{\"prefetchWindow\":\"00:00:00\"}", "prefetchWindow")]
    [InlineData(
        Recursive,
        "{\"prefetchRecentAccessWindow\":\"-00:05:00\"}",
        "prefetchRecentAccessWindow"
    )]
    [InlineData(Recursive, "{\"maxReferralDepth\":0}", "maxReferralDepth")]
    [InlineData(Recursive, "{\"maxCnameChainLength\":0}", "maxCnameChainLength")]
    [InlineData(Recursive, "{\"maxUpstreamQueries\":0}", "maxUpstreamQueries")]
    [InlineData(Recursive, "{\"maxCacheEntries\":0}", "maxCacheEntries")]
    [InlineData(Recursive, "{\"enableRecursion\":\"true\"}", "enableRecursion")]
    [InlineData(
        Recursive,
        "{\"rootHintServersOverride\":[{\"name\":\"a\",\"addresses\":[5]}]}",
        "IP address"
    )]
    [InlineData(Recursive, "{\"trustAnchorsOverride\":[{\"keyTag\":\"x\"}]}", "keyTag")]
    [InlineData(
        Recursive,
        "{\"trustAnchorsOverride\":[{\"keyTag\":1,\"algorithm\":5}]}",
        "algorithm"
    )]
    public async Task Patch_OnRecursiveSettingsWithAnInvalidValue_ReturnsBadRequestAndWritesNothing(
        string url,
        string body,
        string fieldName
    ) => await AssertRejectedAsync(url, body, fieldName);

    /// <summary>
    ///     Accepts supported values including <c>upstreamQueryTimeout</c>,
    ///     <c>overallQueryTimeout</c>, <c>trustAnchorRefreshInterval</c> in the recursive
    ///     settings.
    /// </summary>
    [Theory]
    [InlineData(Recursive, "{\"upstreamQueryTimeout\":\"00:00:00.100\"}")]
    [InlineData(
        Recursive,
        "{\"upstreamQueryTimeout\":\"00:01:00\",\"overallQueryTimeout\":\"00:05:00\"}"
    )]
    [InlineData(
        Recursive,
        "{\"upstreamQueryTimeout\":\"00:00:00.100\",\"overallQueryTimeout\":\"00:00:01\"}"
    )]
    [InlineData(Recursive, "{\"trustAnchorRefreshInterval\":\"49.17:02:47.294\"}")]
    [InlineData(Recursive, "{\"trustAnchorHoldDownDuration\":\"00:00:00\"}")]
    [InlineData(Recursive, "{\"maxStaleServeAge\":\"36500.00:00:00\"}")]
    [InlineData(Recursive, "{\"prefetchWindow\":\"00:00:00.001\"}")]
    [InlineData(Recursive, "{\"maxReferralDepth\":1}")]
    public async Task Patch_OnRecursiveSettingsAtABoundary_IsAccepted(string url, string body) =>
        await AssertAcceptedAsync(url, body);

    /// <summary>
    ///     Rejects invalid values including <c>tcpIdleTimeout</c>, <c>port</c>,
    ///     <c>maxConcurrentTcpConnections</c> in the transport settings and preserves the runtime
    ///     configuration.
    /// </summary>
    [Theory]
    [InlineData(Plain, "{\"tcpIdleTimeout\":\"00:00:00\"}", "tcpIdleTimeout")]
    [InlineData(Plain, "{\"tcpIdleTimeout\":\"-00:00:01\"}", "tcpIdleTimeout")]
    [InlineData(Plain, "{\"tcpIdleTimeout\":\"1.00:00:01\"}", "tcpIdleTimeout")]
    [InlineData(Plain, "{\"tcpIdleTimeout\":30}", "tcpIdleTimeout")]
    [InlineData(Plain, "{\"port\":65536}", "port")]
    [InlineData(Plain, "{\"port\":-1}", "port")]
    [InlineData(Plain, "{\"maxConcurrentTcpConnections\":0}", "maxConcurrentTcpConnections")]
    [InlineData(DnsOverTls, "{\"idleTimeout\":\"00:00:00\"}", "idleTimeout")]
    [InlineData(DnsOverTls, "{\"idleTimeout\":\"1.00:00:01\"}", "idleTimeout")]
    [InlineData(DnsOverTls, "{\"maxConcurrentConnections\":0}", "maxConcurrentConnections")]
    [InlineData(DnsOverTls, "{\"clientIdBaseName\":42}", "clientIdBaseName")]
    [InlineData(
        DnsOverTls,
        "{\"port\":8853,\"clientIdBaseName\":\"*.dns.example\"}",
        "clientIdBaseName"
    )]
    [InlineData(
        DnsOverTls,
        "{\"certificate\":{\"certificateReloadPollInterval\":\"00:00:00\"}}",
        "certificate.certificateReloadPollInterval"
    )]
    [InlineData(
        DnsOverTls,
        "{\"certificate\":{\"certificateReloadPollInterval\":\"49.17:02:47.295\"}}",
        "certificate.certificateReloadPollInterval"
    )]
    [InlineData(DnsOverTls, "{\"certificate\":{\"pfxPath\":5}}", "certificate.pfxPath")]
    [InlineData(DnsOverTls, "{\"certificate\":5}", "certificate")]
    [InlineData(DnsOverTls, "{\"certificate\":{\"allowedProtocols\":[5]}}", "TLS protocol")]
    [InlineData(DnsOverTls, "{\"enable\":\"true\"}", "enable")]
    [InlineData(DnsOverHttps, "{\"maxMessageSizeBytes\":0}", "maxMessageSizeBytes")]
    [InlineData(DnsOverHttps, "{\"maxMessageSizeBytes\":65536}", "maxMessageSizeBytes")]
    [InlineData(DnsOverHttps, "{\"path\":5}", "path")]
    [InlineData(DnsOverHttps, "{\"path\":null}", "path")]
    [InlineData(DnsOverQuic, "{\"idleTimeout\":\"-00:00:30\"}", "idleTimeout")]
    [InlineData(
        DnsOverQuic,
        "{\"maxConcurrentBidirectionalStreams\":0}",
        "maxConcurrentBidirectionalStreams"
    )]
    [InlineData(DnsOverQuic, "{\"maxConcurrentConnections\":0}", "maxConcurrentConnections")]
    [InlineData(DnsOverQuic, "{\"clientIdBaseName\":42}", "clientIdBaseName")]
    [InlineData(
        DnsOverQuic,
        "{\"port\":8853,\"clientIdBaseName\":\"192.0.2.1\"}",
        "clientIdBaseName"
    )]
    [InlineData(
        DnsOverQuic,
        "{\"certificate\":{\"certificateReloadPollInterval\":\"-00:05:00\"}}",
        "certificate.certificateReloadPollInterval"
    )]
    [InlineData(DnsCrypt, "{\"tcpIdleTimeout\":\"00:00:00\"}", "tcpIdleTimeout")]
    [InlineData(
        DnsCrypt,
        "{\"certificateRotationInterval\":\"00:00:00\"}",
        "certificateRotationInterval"
    )]
    [InlineData(
        DnsCrypt,
        "{\"certificateRotationInterval\":\"49.17:02:47.295\"}",
        "certificateRotationInterval"
    )]
    [InlineData(
        DnsCrypt,
        "{\"certificateValidityDuration\":\"-1.00:00:00\"}",
        "certificateValidityDuration"
    )]
    [InlineData(
        DnsCrypt,
        "{\"certificateValidityDuration\":\"49.17:02:47.295\"}",
        "certificateValidityDuration"
    )]
    [InlineData(
        DnsCrypt,
        "{\"certificateRotationInterval\":\"2.00:00:00\",\"certificateValidityDuration\":\"1.00:00:00\"}",
        "certificateValidityDuration"
    )]
    [InlineData(
        DnsCrypt,
        "{\"certificateRotationInterval\":\"1.00:00:00\",\"certificateValidityDuration\":\"1.00:00:00\"}",
        "certificateValidityDuration"
    )]
    [InlineData(
        DnsCrypt,
        "{\"certificateClockSkewTolerance\":\"-00:00:01\"}",
        "certificateClockSkewTolerance"
    )]
    [InlineData(
        DnsCrypt,
        "{\"certificateClockSkewTolerance\":\"49.17:02:47.295\"}",
        "certificateClockSkewTolerance"
    )]
    [InlineData(DnsCrypt, "{\"enabledEsVersions\":[5]}", "cipher")]
    [InlineData(DnsCrypt, "{\"providerName\":5}", "providerName")]
    [InlineData(DnsCrypt, "{\"maxConcurrentTcpConnections\":0}", "maxConcurrentTcpConnections")]
    public async Task Patch_OnTransportSettingsWithAnInvalidValue_ReturnsBadRequestAndWritesNothing(
        string url,
        string body,
        string fieldName
    ) => await AssertRejectedAsync(url, body, fieldName);

    /// <summary>
    ///     Accepts supported values including <c>tcpIdleTimeout</c>, <c>port</c>,
    ///     <c>idleTimeout</c> in the transport settings.
    /// </summary>
    [Theory]
    [InlineData(Plain, "{\"tcpIdleTimeout\":\"00:00:01\"}")]
    [InlineData(Plain, "{\"tcpIdleTimeout\":\"1.00:00:00\"}")]
    [InlineData(Plain, "{\"port\":0}")]
    [InlineData(Plain, "{\"port\":65535}")]
    [InlineData(DnsOverTls, "{\"idleTimeout\":\"00:00:01\"}")]
    [InlineData(
        DnsOverTls,
        "{\"certificate\":{\"certificateReloadPollInterval\":\"49.17:02:47.294\"}}"
    )]
    [InlineData(DnsOverHttps, "{\"maxMessageSizeBytes\":1}")]
    [InlineData(DnsOverHttps, "{\"maxMessageSizeBytes\":65535}")]
    [InlineData(DnsOverQuic, "{\"maxConcurrentBidirectionalStreams\":1}")]
    [InlineData(DnsCrypt, "{\"certificateClockSkewTolerance\":\"00:00:00\"}")]
    [InlineData(DnsCrypt, "{\"certificateClockSkewTolerance\":\"49.17:02:47.294\"}")]
    [InlineData(
        DnsCrypt,
        "{\"certificateRotationInterval\":\"1.00:00:00\",\"certificateValidityDuration\":\"1.00:00:00.001\"}"
    )]
    public async Task Patch_OnTransportSettingsAtABoundary_IsAccepted(string url, string body) =>
        await AssertAcceptedAsync(url, body);

    /// <summary>
    ///     Rejects invalid values including <c>httpPort</c>, <c>httpsPort</c>, <c>certificate</c>
    ///     in the web listener settings and preserves the runtime configuration.
    /// </summary>
    [Theory]
    [InlineData(WebListen, "{\"httpPort\":0}", "httpPort")]
    [InlineData(WebListen, "{\"httpPort\":65536}", "httpPort")]
    [InlineData(WebListen, "{\"httpsPort\":\"443\"}", "httpsPort")]
    [InlineData(
        WebListen,
        "{\"certificate\":{\"certificateReloadPollInterval\":\"00:00:00\"}}",
        "certificate.certificateReloadPollInterval"
    )]
    [InlineData(
        WebListen,
        "{\"certificate\":{\"certificateReloadPollInterval\":\"-00:05:00\"}}",
        "certificate.certificateReloadPollInterval"
    )]
    [InlineData(
        WebListen,
        "{\"certificate\":{\"certificateReloadPollInterval\":\"49.17:02:47.295\"}}",
        "certificate.certificateReloadPollInterval"
    )]
    [InlineData(WebListen, "{\"certificate\":{\"pfxPassword\":5}}", "certificate.pfxPassword")]
    [InlineData(WebListen, "{\"certificate\":[]}", "certificate")]
    [InlineData(
        WebListen,
        "{\"certificate\":{\"selfSignedSubjectAlternativeNames\":[5]}}",
        "certificate.selfSignedSubjectAlternativeNames"
    )]
    public async Task Patch_OnWebListenSettingsWithAnInvalidValue_ReturnsBadRequestAndWritesNothing(
        string url,
        string body,
        string fieldName
    ) => await AssertRejectedAsync(url, body, fieldName);

    /// <summary>
    ///     Accepts supported values including <c>httpPort</c>, <c>httpsPort</c>,
    ///     <c>certificate</c> in the web listener settings.
    /// </summary>
    [Theory]
    [InlineData(WebListen, "{\"httpPort\":1}")]
    [InlineData(WebListen, "{\"httpsPort\":65535}")]
    [InlineData(
        WebListen,
        "{\"certificate\":{\"certificateReloadPollInterval\":\"49.17:02:47.294\"}}"
    )]
    public async Task Patch_OnWebListenSettingsAtABoundary_IsAccepted(string url, string body) =>
        await AssertAcceptedAsync(url, body);

    private const string Branding = "/api/branding-settings";
    private const string DnssecKeyRollover = "/api/dnssec-key-rollover-settings";
    private const string Dns64 = "/api/dns64-settings";
    private const string Appearance = "/api/appearance-settings";
    private const string AppearanceMine = "/api/appearance-settings/me";
    private const string ClientPresence = "/api/client-presence-settings";
    private const string AdminLoginRateLimit = "/api/admin-login-rate-limit-settings";
    private const string DnsPipeline = "/api/dns-pipeline-settings";
    private const string Filtering = "/api/filtering-settings";
    private const string Acme = "/api/acme-settings";
    private const string Notify = "/api/notify-settings";
    private const string MacVendor = "/api/mac-vendor-settings";
    private const string PtrSync = "/api/ptr-sync-settings";
    private const string OutboundQuery = "/api/outbound-query-settings";
    private const string Rewrite = "/api/rewrite-settings";
    private const string SecondaryZoneRefresh = "/api/secondary-zone-refresh-settings";
    private const string ReverseProxy = "/api/reverse-proxy-settings";
    private const string NotificationDelivery = "/api/notification-delivery-settings";
    private const string DnssecPolicy = "/api/dnssec-policy-settings";
    private const string ZoneSigning = "/api/zone-signing-settings";
    private const string OidcSso = "/api/sso-settings";
    private const string ZoneTransfer = "/api/zone-transfer-settings";
    private const string ZoneTransferClient = "/api/zone-transfer-client-settings";
    private const string Smtp = "/api/smtp-settings";
    private const string Tsig = "/api/tsig-settings";
    private const string SelfUpdate = "/api/self-update-settings";

    /// <summary>
    ///     Rejects invalid values including <c>siteTitle</c>, <c>logoDataUri</c>,
    ///     <c>hostnameString</c> in the branding settings and preserves the runtime
    ///     configuration.
    /// </summary>
    [Theory]
    [InlineData(Branding, "{\"siteTitle\":5}", "siteTitle")]
    [InlineData(Branding, "{\"logoDataUri\":5}", "logoDataUri")]
    [InlineData(Branding, "{\"hostnameString\":null}", "hostnameString")]
    [InlineData(Branding, "{\"hostnameString\":7}", "hostnameString")]
    [InlineData(Branding, "{\"versionString\":true}", "versionString")]
    [InlineData(Branding, "{\"enableChaosVersionQueries\":\"yes\"}", "enableChaosVersionQueries")]
    public async Task Patch_OnBrandingSettingsWithAnInvalidValue_ReturnsBadRequestAndWritesNothing(
        string url,
        string body,
        string fieldName
    ) => await AssertRejectedAsync(url, body, fieldName);

    /// <summary>
    ///     Accepts supported values for <c>siteTitle</c>, <c>enableChaosVersionQueries</c> in the
    ///     branding settings.
    /// </summary>
    [Theory]
    [InlineData(Branding, "{\"siteTitle\":null}")]
    [InlineData(Branding, "{\"enableChaosVersionQueries\":false}")]
    public async Task Patch_OnBrandingSettingsAtABoundary_IsAccepted(string url, string body) =>
        await AssertAcceptedAsync(url, body);

    /// <summary>
    ///     Rejects invalid values for <c>propagationDelay</c>, <c>externalParentDsTtl</c>,
    ///     <c>pollInterval</c> in the dnssec key rollover settings and preserves the runtime
    ///     configuration.
    /// </summary>
    [Theory]
    [InlineData(DnssecKeyRollover, "{\"propagationDelay\":\"-00:00:01\"}", "propagationDelay")]
    [InlineData(DnssecKeyRollover, "{\"propagationDelay\":\"36500.00:00:01\"}", "propagationDelay")]
    [InlineData(DnssecKeyRollover, "{\"propagationDelay\":5}", "propagationDelay")]
    [InlineData(DnssecKeyRollover, "{\"externalParentDsTtl\":\"00:00:00\"}", "externalParentDsTtl")]
    [InlineData(DnssecKeyRollover, "{\"pollInterval\":\"00:00:00\"}", "pollInterval")]
    [InlineData(DnssecKeyRollover, "{\"pollInterval\":\"49.17:02:47.295\"}", "pollInterval")]
    public async Task Patch_OnDnssecKeyRolloverSettingsWithAnInvalidValue_ReturnsBadRequestAndWritesNothing(
        string url,
        string body,
        string fieldName
    ) => await AssertRejectedAsync(url, body, fieldName);

    /// <summary>
    ///     Accepts supported values for <c>propagationDelay</c>, <c>pollInterval</c> in the
    ///     dnssec key rollover settings.
    /// </summary>
    [Theory]
    [InlineData(DnssecKeyRollover, "{\"propagationDelay\":\"00:00:00\"}")]
    [InlineData(DnssecKeyRollover, "{\"propagationDelay\":\"36500.00:00:00\"}")]
    [InlineData(DnssecKeyRollover, "{\"pollInterval\":\"49.17:02:47.294\"}")]
    public async Task Patch_OnDnssecKeyRolloverSettingsAtABoundary_IsAccepted(
        string url,
        string body
    ) => await AssertAcceptedAsync(url, body);

    /// <summary>
    ///     Rejects invalid values for <c>enable</c>, <c>synthesisPrefix</c> in the DNS64 settings
    ///     and preserves the runtime configuration.
    /// </summary>
    [Theory]
    [InlineData(Dns64, "{\"enable\":\"yes\"}", "enable")]
    [InlineData(Dns64, "{\"synthesisPrefix\":5}", "synthesisPrefix")]
    [InlineData(Dns64, "{\"synthesisPrefix\":null}", "synthesisPrefix")]
    public async Task Patch_OnDns64SettingsWithAnInvalidValue_ReturnsBadRequestAndWritesNothing(
        string url,
        string body,
        string fieldName
    ) => await AssertRejectedAsync(url, body, fieldName);

    /// <summary>
    ///     Accepts supported values for <c>enable</c> in the DNS64 settings.
    /// </summary>
    [Theory]
    [InlineData(Dns64, "{\"enable\":true}")]
    public async Task Patch_OnDns64SettingsAtABoundary_IsAccepted(string url, string body) =>
        await AssertAcceptedAsync(url, body);

    /// <summary>
    ///     Rejects invalid values for <c>palette</c>, <c>mode</c> in the appearance settings and
    ///     preserves the runtime configuration.
    /// </summary>
    [Theory]
    [InlineData(Appearance, "{\"palette\":5}", "palette")]
    [InlineData(Appearance, "{\"mode\":5}", "mode")]
    [InlineData(Appearance, "{\"mode\":null}", "mode")]
    [InlineData(Appearance, "{\"palette\":\"Chartreuse\"}", "palette")]
    public async Task Patch_OnAppearanceSettingsWithAnInvalidValue_ReturnsBadRequestAndWritesNothing(
        string url,
        string body,
        string fieldName
    ) => await AssertRejectedAsync(url, body, fieldName);

    /// <summary>
    ///     Accepts supported values for <c>palette</c>, <c>mode</c> in the appearance settings.
    /// </summary>
    [Theory]
    [InlineData(Appearance, "{\"palette\":\"Amber\",\"mode\":\"Dark\"}")]
    public async Task Patch_OnAppearanceSettingsAtABoundary_IsAccepted(string url, string body) =>
        await AssertAcceptedAsync(url, body);

    /// <summary>
    ///     Rejects invalid values for <c>palette</c>, <c>mode</c> in the appearance mine settings
    ///     and preserves the runtime configuration.
    /// </summary>
    [Theory]
    [InlineData(AppearanceMine, "{\"palette\":5}", "palette")]
    [InlineData(AppearanceMine, "{\"mode\":true}", "mode")]
    [InlineData(AppearanceMine, "{\"mode\":\"NotAMode\"}", "mode")]
    public async Task Patch_OnAppearanceMineSettingsWithAnInvalidValue_ReturnsBadRequestAndWritesNothing(
        string url,
        string body,
        string fieldName
    ) => await AssertRejectedAsync(url, body, fieldName);

    /// <summary>
    ///     Rejects invalid values including <c>onlineWindow</c>, <c>flushInterval</c>,
    ///     <c>neighborTablePollInterval</c> in the client presence settings and preserves the
    ///     runtime configuration.
    /// </summary>
    [Theory]
    [InlineData(ClientPresence, "{\"onlineWindow\":\"00:00:00\"}", "onlineWindow")]
    [InlineData(ClientPresence, "{\"onlineWindow\":\"36500.00:00:01\"}", "onlineWindow")]
    [InlineData(ClientPresence, "{\"flushInterval\":\"49.17:02:47.295\"}", "flushInterval")]
    [InlineData(
        ClientPresence,
        "{\"neighborTablePollInterval\":\"-00:00:01\"}",
        "neighborTablePollInterval"
    )]
    [InlineData(ClientPresence, "{\"flushInterval\":5}", "flushInterval")]
    [InlineData(
        ClientPresence,
        "{\"enableNeighborTableSignal\":\"no\"}",
        "enableNeighborTableSignal"
    )]
    public async Task Patch_OnClientPresenceSettingsWithAnInvalidValue_ReturnsBadRequestAndWritesNothing(
        string url,
        string body,
        string fieldName
    ) => await AssertRejectedAsync(url, body, fieldName);

    /// <summary>
    ///     Accepts supported values for <c>onlineWindow</c>, <c>flushInterval</c>,
    ///     <c>neighborTablePollInterval</c> in the client presence settings.
    /// </summary>
    [Theory]
    [InlineData(ClientPresence, "{\"onlineWindow\":\"36500.00:00:00\"}")]
    [InlineData(ClientPresence, "{\"flushInterval\":\"49.17:02:47.294\"}")]
    [InlineData(ClientPresence, "{\"neighborTablePollInterval\":\"00:00:00.001\"}")]
    public async Task Patch_OnClientPresenceSettingsAtABoundary_IsAccepted(
        string url,
        string body
    ) => await AssertAcceptedAsync(url, body);

    /// <summary>
    ///     Rejects invalid values for <c>enable</c>, <c>permitLimit</c>, <c>window</c> in the
    ///     admin login rate limit settings and preserves the runtime configuration.
    /// </summary>
    [Theory]
    [InlineData(AdminLoginRateLimit, "{\"enable\":1}", "enable")]
    [InlineData(AdminLoginRateLimit, "{\"permitLimit\":0}", "permitLimit")]
    [InlineData(AdminLoginRateLimit, "{\"permitLimit\":\"5\"}", "permitLimit")]
    [InlineData(AdminLoginRateLimit, "{\"permitLimit\":1.5}", "permitLimit")]
    [InlineData(AdminLoginRateLimit, "{\"window\":\"00:00:00\"}", "window")]
    [InlineData(AdminLoginRateLimit, "{\"window\":\"49.17:02:47.295\"}", "window")]
    [InlineData(AdminLoginRateLimit, "{\"window\":300}", "window")]
    public async Task Patch_OnAdminLoginRateLimitSettingsWithAnInvalidValue_ReturnsBadRequestAndWritesNothing(
        string url,
        string body,
        string fieldName
    ) => await AssertRejectedAsync(url, body, fieldName);

    /// <summary>
    ///     Accepts supported values for <c>permitLimit</c>, <c>window</c> in the admin login rate
    ///     limit settings.
    /// </summary>
    [Theory]
    [InlineData(AdminLoginRateLimit, "{\"permitLimit\":1}")]
    [InlineData(AdminLoginRateLimit, "{\"window\":\"49.17:02:47.294\"}")]
    public async Task Patch_OnAdminLoginRateLimitSettingsAtABoundary_IsAccepted(
        string url,
        string body
    ) => await AssertAcceptedAsync(url, body);

    /// <summary>
    ///     Rejects invalid values including <c>workerCount</c>, <c>maxConcurrentQueries</c>,
    ///     <c>channelCapacity</c> in the DNS pipeline settings and preserves the runtime
    ///     configuration.
    /// </summary>
    [Theory]
    [InlineData(DnsPipeline, "{\"workerCount\":0}", "workerCount")]
    [InlineData(DnsPipeline, "{\"workerCount\":\"4\"}", "workerCount")]
    [InlineData(DnsPipeline, "{\"workerCount\":2.5}", "workerCount")]
    [InlineData(DnsPipeline, "{\"maxConcurrentQueries\":0}", "maxConcurrentQueries")]
    [InlineData(DnsPipeline, "{\"channelCapacity\":0}", "channelCapacity")]
    [InlineData(DnsPipeline, "{\"maxUdpPayloadSizeOctets\":0}", "maxUdpPayloadSizeOctets")]
    [InlineData(DnsPipeline, "{\"maxUdpPayloadSizeOctets\":65536}", "maxUdpPayloadSizeOctets")]
    [InlineData(DnsPipeline, "{\"maxUdpAmplificationFactor\":0}", "maxUdpAmplificationFactor")]
    [InlineData(
        DnsPipeline,
        "{\"maxUdpAmplificationFactor\":\"big\"}",
        "maxUdpAmplificationFactor"
    )]
    [InlineData(
        DnsPipeline,
        "{\"minUdpAmplificationFloorSizeOctets\":65536}",
        "minUdpAmplificationFloorSizeOctets"
    )]
    public async Task Patch_OnDnsPipelineSettingsWithAnInvalidValue_ReturnsBadRequestAndWritesNothing(
        string url,
        string body,
        string fieldName
    ) => await AssertRejectedAsync(url, body, fieldName);

    /// <summary>
    ///     Accepts supported values including <c>workerCount</c>, <c>maxUdpPayloadSizeOctets</c>,
    ///     <c>maxUdpAmplificationFactor</c> in the DNS pipeline settings.
    /// </summary>
    [Theory]
    [InlineData(DnsPipeline, "{\"workerCount\":1}")]
    [InlineData(DnsPipeline, "{\"maxUdpPayloadSizeOctets\":65535}")]
    [InlineData(DnsPipeline, "{\"maxUdpAmplificationFactor\":0.5}")]
    [InlineData(DnsPipeline, "{\"minUdpAmplificationFloorSizeOctets\":1}")]
    public async Task Patch_OnDnsPipelineSettingsAtABoundary_IsAccepted(string url, string body) =>
        await AssertAcceptedAsync(url, body);

    /// <summary>
    ///     Rejects invalid values including <c>enable</c>, <c>blockResponseMode</c>,
    ///     <c>sinkholeAddressV4</c> in the filtering settings and preserves the runtime
    ///     configuration.
    /// </summary>
    [Theory]
    [InlineData(Filtering, "{\"enable\":\"yes\"}", "enable")]
    [InlineData(Filtering, "{\"blockResponseMode\":5}", "blockResponseMode")]
    [InlineData(Filtering, "{\"blockResponseMode\":\"NotARealMode\"}", "blockResponseMode")]
    [InlineData(Filtering, "{\"sinkholeAddressV4\":5}", "sinkholeAddressV4")]
    [InlineData(Filtering, "{\"sinkholeAddressV4\":\"2001:db8::1\"}", "IPv4 address")]
    [InlineData(Filtering, "{\"sinkholeAddressV6\":null}", "sinkholeAddressV6")]
    [InlineData(Filtering, "{\"sinkholeTimeToLiveSeconds\":-1}", "sinkholeTimeToLiveSeconds")]
    [InlineData(
        Filtering,
        "{\"sinkholeTimeToLiveSeconds\":2147483648}",
        "sinkholeTimeToLiveSeconds"
    )]
    [InlineData(Filtering, "{\"sinkholeTimeToLiveSeconds\":\"60\"}", "sinkholeTimeToLiveSeconds")]
    [InlineData(Filtering, "{\"precedence\":5}", "precedence")]
    [InlineData(Filtering, "{\"blockCnameCloaking\":\"x\"}", "blockCnameCloaking")]
    public async Task Patch_OnFilteringSettingsWithAnInvalidValue_ReturnsBadRequestAndWritesNothing(
        string url,
        string body,
        string fieldName
    ) => await AssertRejectedAsync(url, body, fieldName);

    /// <summary>
    ///     Accepts supported values for <c>sinkholeTimeToLiveSeconds</c>, <c>precedence</c> in
    ///     the filtering settings.
    /// </summary>
    [Theory]
    [InlineData(Filtering, "{\"sinkholeTimeToLiveSeconds\":0}")]
    [InlineData(Filtering, "{\"sinkholeTimeToLiveSeconds\":2147483647}")]
    [InlineData(Filtering, "{\"precedence\":\"BlockWins\"}")]
    public async Task Patch_OnFilteringSettingsAtABoundary_IsAccepted(string url, string body) =>
        await AssertAcceptedAsync(url, body);

    /// <summary>
    ///     Rejects invalid values including <c>enable</c>, <c>directoryUri</c>,
    ///     <c>contactEmails</c> in the ACME settings and preserves the runtime configuration.
    /// </summary>
    [Theory]
    [InlineData(Acme, "{\"enable\":\"yes\"}", "enable")]
    [InlineData(Acme, "{\"directoryUri\":5}", "directoryUri")]
    [InlineData(Acme, "{\"contactEmails\":\"a@b.c\"}", "contactEmails")]
    [InlineData(Acme, "{\"contactEmails\":[5]}", "contactEmails")]
    [InlineData(Acme, "{\"domains\":{}}", "domains")]
    [InlineData(Acme, "{\"renewBeforeExpiration\":\"00:00:00\"}", "renewBeforeExpiration")]
    [InlineData(Acme, "{\"renewBeforeExpiration\":\"36500.00:00:01\"}", "renewBeforeExpiration")]
    [InlineData(Acme, "{\"pollInterval\":\"00:00:00\"}", "pollInterval")]
    [InlineData(Acme, "{\"pollInterval\":\"49.17:02:47.295\"}", "pollInterval")]
    [InlineData(Acme, "{\"pollInterval\":12}", "pollInterval")]
    [InlineData(Acme, "{\"accountStateFilePath\":5}", "accountStateFilePath")]
    [InlineData(Acme, "{\"certificateDirectoryPath\":false}", "certificateDirectoryPath")]
    [InlineData(Acme, "{\"csrOrganization\":5}", "csrOrganization")]
    [InlineData(
        Acme,
        "{\"caaAutoManagement\":{\"defaultEnabled\":\"x\"}}",
        "caaAutoManagement.defaultEnabled"
    )]
    [InlineData(
        Acme,
        "{\"caaAutoManagement\":{\"defaultIssuerDomain\":5}}",
        "caaAutoManagement.defaultIssuerDomain"
    )]
    public async Task Patch_OnAcmeSettingsWithAnInvalidValue_ReturnsBadRequestAndWritesNothing(
        string url,
        string body,
        string fieldName
    ) => await AssertRejectedAsync(url, body, fieldName);

    /// <summary>
    ///     Accepts supported values for <c>pollInterval</c>, <c>renewBeforeExpiration</c> in the
    ///     ACME settings.
    /// </summary>
    [Theory]
    [InlineData(Acme, "{\"pollInterval\":\"49.17:02:47.294\"}")]
    [InlineData(Acme, "{\"renewBeforeExpiration\":\"36500.00:00:00\"}")]
    [InlineData(Acme, "{\"pollInterval\":\"00:00:00.001\"}")]
    public async Task Patch_OnAcmeSettingsAtABoundary_IsAccepted(string url, string body) =>
        await AssertAcceptedAsync(url, body);

    /// <summary>
    ///     Rejects invalid values including <c>maxAttempts</c>, <c>responseTimeout</c>,
    ///     <c>retryDelay</c> in the notify settings and preserves the runtime configuration.
    /// </summary>
    [Theory]
    [InlineData(Notify, "{\"maxAttempts\":0}", "maxAttempts")]
    [InlineData(Notify, "{\"maxAttempts\":\"3\"}", "maxAttempts")]
    [InlineData(Notify, "{\"responseTimeout\":\"00:00:00\"}", "responseTimeout")]
    [InlineData(Notify, "{\"responseTimeout\":\"49.17:02:47.295\"}", "responseTimeout")]
    [InlineData(Notify, "{\"retryDelay\":\"-00:00:01\"}", "retryDelay")]
    [InlineData(Notify, "{\"retryDelay\":3}", "retryDelay")]
    [InlineData(Notify, "{\"secondaryPort\":0}", "secondaryPort")]
    [InlineData(Notify, "{\"secondaryPort\":65536}", "secondaryPort")]
    public async Task Patch_OnNotifySettingsWithAnInvalidValue_ReturnsBadRequestAndWritesNothing(
        string url,
        string body,
        string fieldName
    ) => await AssertRejectedAsync(url, body, fieldName);

    /// <summary>
    ///     Accepts supported values for <c>maxAttempts</c>, <c>secondaryPort</c>,
    ///     <c>responseTimeout</c> in the notify settings.
    /// </summary>
    [Theory]
    [InlineData(Notify, "{\"maxAttempts\":1}")]
    [InlineData(Notify, "{\"secondaryPort\":1}")]
    [InlineData(Notify, "{\"secondaryPort\":65535}")]
    [InlineData(Notify, "{\"responseTimeout\":\"49.17:02:47.294\"}")]
    public async Task Patch_OnNotifySettingsAtABoundary_IsAccepted(string url, string body) =>
        await AssertAcceptedAsync(url, body);

    /// <summary>
    ///     Rejects invalid values including <c>enableAutomaticRefresh</c>,
    ///     <c>refreshInterval</c>, <c>maLRegistryUrl</c> in the MAC vendor settings and preserves
    ///     the runtime configuration.
    /// </summary>
    [Theory]
    [InlineData(MacVendor, "{\"enableAutomaticRefresh\":\"yes\"}", "enableAutomaticRefresh")]
    [InlineData(MacVendor, "{\"refreshInterval\":\"23:59:59\"}", "refreshInterval")]
    [InlineData(MacVendor, "{\"refreshInterval\":\"36500.00:00:01\"}", "refreshInterval")]
    [InlineData(MacVendor, "{\"refreshInterval\":14}", "refreshInterval")]
    [InlineData(MacVendor, "{\"maLRegistryUrl\":5}", "maLRegistryUrl")]
    [InlineData(MacVendor, "{\"maMRegistryUrl\":\"ftp://x/y\"}", "maMRegistryUrl")]
    [InlineData(MacVendor, "{\"maSRegistryUrl\":null}", "maSRegistryUrl")]
    public async Task Patch_OnMacVendorSettingsWithAnInvalidValue_ReturnsBadRequestAndWritesNothing(
        string url,
        string body,
        string fieldName
    ) => await AssertRejectedAsync(url, body, fieldName);

    /// <summary>
    ///     Accepts supported values for <c>refreshInterval</c> in the MAC vendor settings.
    /// </summary>
    [Theory]
    [InlineData(MacVendor, "{\"refreshInterval\":\"1.00:00:00\"}")]
    [InlineData(MacVendor, "{\"refreshInterval\":\"36500.00:00:00\"}")]
    public async Task Patch_OnMacVendorSettingsAtABoundary_IsAccepted(string url, string body) =>
        await AssertAcceptedAsync(url, body);

    /// <summary>
    ///     Rejects invalid values for <c>defaultEnabled</c>,
    ///     <c>defaultIpv4ReverseZonePrefixBits</c>, <c>defaultIpv6ReverseZonePrefixBits</c> in
    ///     the PTR sync settings and preserves the runtime configuration.
    /// </summary>
    [Theory]
    [InlineData(PtrSync, "{\"defaultEnabled\":\"yes\"}", "defaultEnabled")]
    [InlineData(
        PtrSync,
        "{\"defaultIpv4ReverseZonePrefixBits\":23}",
        "defaultIpv4ReverseZonePrefixBits"
    )]
    [InlineData(
        PtrSync,
        "{\"defaultIpv4ReverseZonePrefixBits\":31}",
        "defaultIpv4ReverseZonePrefixBits"
    )]
    [InlineData(
        PtrSync,
        "{\"defaultIpv4ReverseZonePrefixBits\":\"24\"}",
        "defaultIpv4ReverseZonePrefixBits"
    )]
    [InlineData(
        PtrSync,
        "{\"defaultIpv6ReverseZonePrefixBits\":15}",
        "defaultIpv6ReverseZonePrefixBits"
    )]
    [InlineData(
        PtrSync,
        "{\"defaultIpv6ReverseZonePrefixBits\":125}",
        "defaultIpv6ReverseZonePrefixBits"
    )]
    [InlineData(
        PtrSync,
        "{\"defaultIpv6ReverseZonePrefixBits\":50}",
        "defaultIpv6ReverseZonePrefixBits"
    )]
    [InlineData(
        PtrSync,
        "{\"defaultIpv6ReverseZonePrefixBits\":64.5}",
        "defaultIpv6ReverseZonePrefixBits"
    )]
    public async Task Patch_OnPtrSyncSettingsWithAnInvalidValue_ReturnsBadRequestAndWritesNothing(
        string url,
        string body,
        string fieldName
    ) => await AssertRejectedAsync(url, body, fieldName);

    /// <summary>
    ///     Accepts supported values for <c>defaultIpv4ReverseZonePrefixBits</c>,
    ///     <c>defaultIpv6ReverseZonePrefixBits</c> in the PTR sync settings.
    /// </summary>
    [Theory]
    [InlineData(PtrSync, "{\"defaultIpv4ReverseZonePrefixBits\":24}")]
    [InlineData(PtrSync, "{\"defaultIpv4ReverseZonePrefixBits\":30}")]
    [InlineData(PtrSync, "{\"defaultIpv6ReverseZonePrefixBits\":16}")]
    [InlineData(PtrSync, "{\"defaultIpv6ReverseZonePrefixBits\":124}")]
    public async Task Patch_OnPtrSyncSettingsAtABoundary_IsAccepted(string url, string body) =>
        await AssertAcceptedAsync(url, body);

    /// <summary>
    ///     Rejects invalid values for <c>enableSourcePortPool</c>,
    ///     <c>poolSizePerAddressFamily</c>, <c>excludedSourcePorts</c> in the outbound query
    ///     settings and preserves the runtime configuration.
    /// </summary>
    [Theory]
    [InlineData(OutboundQuery, "{\"enableSourcePortPool\":\"x\"}", "enableSourcePortPool")]
    [InlineData(OutboundQuery, "{\"poolSizePerAddressFamily\":0}", "poolSizePerAddressFamily")]
    [InlineData(OutboundQuery, "{\"poolSizePerAddressFamily\":65536}", "poolSizePerAddressFamily")]
    [InlineData(
        OutboundQuery,
        "{\"poolSizePerAddressFamily\":\"128\"}",
        "poolSizePerAddressFamily"
    )]
    [InlineData(OutboundQuery, "{\"excludedSourcePorts\":5}", "excludedSourcePorts")]
    [InlineData(OutboundQuery, "{\"excludedSourcePorts\":[\"53\"]}", "excludedSourcePorts")]
    [InlineData(OutboundQuery, "{\"excludedSourcePorts\":[0]}", "excludedSourcePorts")]
    [InlineData(OutboundQuery, "{\"excludedSourcePorts\":[65536]}", "excludedSourcePorts")]
    [InlineData(OutboundQuery, "{\"excludedSourcePorts\":[1.5]}", "excludedSourcePorts")]
    public async Task Patch_OnOutboundQuerySettingsWithAnInvalidValue_ReturnsBadRequestAndWritesNothing(
        string url,
        string body,
        string fieldName
    ) => await AssertRejectedAsync(url, body, fieldName);

    /// <summary>
    ///     Accepts supported values for <c>poolSizePerAddressFamily</c>,
    ///     <c>excludedSourcePorts</c> in the outbound query settings.
    /// </summary>
    [Theory]
    [InlineData(OutboundQuery, "{\"poolSizePerAddressFamily\":1}")]
    [InlineData(OutboundQuery, "{\"poolSizePerAddressFamily\":65535}")]
    [InlineData(OutboundQuery, "{\"excludedSourcePorts\":[1,65535]}")]
    [InlineData(OutboundQuery, "{\"excludedSourcePorts\":[]}")]
    public async Task Patch_OnOutboundQuerySettingsAtABoundary_IsAccepted(
        string url,
        string body
    ) => await AssertAcceptedAsync(url, body);

    /// <summary>
    ///     Rejects invalid values for <c>enable</c>, <c>timeToLiveSeconds</c> in the rewrite
    ///     settings and preserves the runtime configuration.
    /// </summary>
    [Theory]
    [InlineData(Rewrite, "{\"enable\":\"yes\"}", "enable")]
    [InlineData(Rewrite, "{\"timeToLiveSeconds\":-1}", "timeToLiveSeconds")]
    [InlineData(Rewrite, "{\"timeToLiveSeconds\":2147483648}", "timeToLiveSeconds")]
    [InlineData(Rewrite, "{\"timeToLiveSeconds\":\"60\"}", "timeToLiveSeconds")]
    public async Task Patch_OnRewriteSettingsWithAnInvalidValue_ReturnsBadRequestAndWritesNothing(
        string url,
        string body,
        string fieldName
    ) => await AssertRejectedAsync(url, body, fieldName);

    /// <summary>
    ///     Accepts supported values for <c>timeToLiveSeconds</c> in the rewrite settings.
    /// </summary>
    [Theory]
    [InlineData(Rewrite, "{\"timeToLiveSeconds\":0}")]
    [InlineData(Rewrite, "{\"timeToLiveSeconds\":2147483647}")]
    public async Task Patch_OnRewriteSettingsAtABoundary_IsAccepted(string url, string body) =>
        await AssertAcceptedAsync(url, body);

    /// <summary>
    ///     Rejects invalid values for <c>pollInterval</c>, <c>defaultRetryInterval</c> in the
    ///     secondary zone refresh settings and preserves the runtime configuration.
    /// </summary>
    [Theory]
    [InlineData(SecondaryZoneRefresh, "{\"pollInterval\":\"00:00:00\"}", "pollInterval")]
    [InlineData(SecondaryZoneRefresh, "{\"pollInterval\":\"49.17:02:47.295\"}", "pollInterval")]
    [InlineData(SecondaryZoneRefresh, "{\"pollInterval\":15}", "pollInterval")]
    [InlineData(
        SecondaryZoneRefresh,
        "{\"defaultRetryInterval\":\"-00:00:01\"}",
        "defaultRetryInterval"
    )]
    [InlineData(
        SecondaryZoneRefresh,
        "{\"defaultRetryInterval\":\"49.17:02:47.295\"}",
        "defaultRetryInterval"
    )]
    public async Task Patch_OnSecondaryZoneRefreshSettingsWithAnInvalidValue_ReturnsBadRequestAndWritesNothing(
        string url,
        string body,
        string fieldName
    ) => await AssertRejectedAsync(url, body, fieldName);

    /// <summary>
    ///     Accepts supported values for <c>pollInterval</c>, <c>defaultRetryInterval</c> in the
    ///     secondary zone refresh settings.
    /// </summary>
    [Theory]
    [InlineData(SecondaryZoneRefresh, "{\"pollInterval\":\"49.17:02:47.294\"}")]
    [InlineData(SecondaryZoneRefresh, "{\"defaultRetryInterval\":\"00:00:00.001\"}")]
    public async Task Patch_OnSecondaryZoneRefreshSettingsAtABoundary_IsAccepted(
        string url,
        string body
    ) => await AssertAcceptedAsync(url, body);

    /// <summary>
    ///     Rejects invalid values including <c>enable</c>, <c>knownProxies</c>,
    ///     <c>knownNetworks</c> in the reverse proxy settings and preserves the runtime
    ///     configuration.
    /// </summary>
    [Theory]
    [InlineData(ReverseProxy, "{\"enable\":\"yes\"}", "enable")]
    [InlineData(ReverseProxy, "{\"knownProxies\":\"10.0.0.1\"}", "knownProxies")]
    [InlineData(ReverseProxy, "{\"knownProxies\":[5]}", "knownProxies")]
    [InlineData(ReverseProxy, "{\"knownProxies\":[\"nope\"]}", "nope")]
    [InlineData(ReverseProxy, "{\"knownProxies\":null}", "knownProxies")]
    [InlineData(ReverseProxy, "{\"knownNetworks\":{}}", "knownNetworks")]
    [InlineData(ReverseProxy, "{\"knownNetworks\":[\"10.0.0.0/99\"]}", "10.0.0.0/99")]
    [InlineData(ReverseProxy, "{\"sharedSecretHeaderName\":5}", "sharedSecretHeaderName")]
    [InlineData(ReverseProxy, "{\"sharedSecret\":5}", "sharedSecret")]
    [InlineData(ReverseProxy, "{\"dnsOverTls\":[]}", "dnsOverTls")]
    [InlineData(ReverseProxy, "{\"dnsOverTls\":{\"enable\":\"x\"}}", "dnsOverTls.enable")]
    [InlineData(ReverseProxy, "{\"dnsOverTls\":{\"knownProxies\":[5]}}", "dnsOverTls.knownProxies")]
    [InlineData(
        ReverseProxy,
        "{\"dnsOverTls\":{\"knownNetworks\":\"x\"}}",
        "dnsOverTls.knownNetworks"
    )]
    public async Task Patch_OnReverseProxySettingsWithAnInvalidValue_ReturnsBadRequestAndWritesNothing(
        string url,
        string body,
        string fieldName
    ) => await AssertRejectedAsync(url, body, fieldName);

    /// <summary>
    ///     Accepts supported values for <c>knownProxies</c>, <c>knownNetworks</c> in the reverse
    ///     proxy settings.
    /// </summary>
    [Theory]
    [InlineData(ReverseProxy, "{\"knownProxies\":[]}")]
    [InlineData(ReverseProxy, "{\"knownNetworks\":[\"10.0.0.0/24\"]}")]
    public async Task Patch_OnReverseProxySettingsAtABoundary_IsAccepted(string url, string body) =>
        await AssertAcceptedAsync(url, body);

    /// <summary>
    ///     Rejects invalid values for <c>initialRetryDelay</c>, <c>maxRetryDelay</c>,
    ///     <c>requestTimeout</c> in the notification delivery settings and preserves the runtime
    ///     configuration.
    /// </summary>
    [Theory]
    [InlineData(NotificationDelivery, "{\"initialRetryDelay\":\"00:00:00\"}", "initialRetryDelay")]
    [InlineData(
        NotificationDelivery,
        "{\"initialRetryDelay\":\"49.17:02:47.295\"}",
        "initialRetryDelay"
    )]
    [InlineData(NotificationDelivery, "{\"maxRetryDelay\":-1}", "maxRetryDelay")]
    [InlineData(NotificationDelivery, "{\"maxRetryDelay\":\"49.17:02:47.295\"}", "maxRetryDelay")]
    [InlineData(NotificationDelivery, "{\"requestTimeout\":\"00:00:00\"}", "requestTimeout")]
    [InlineData(NotificationDelivery, "{\"requestTimeout\":\"24.20:31:23.648\"}", "requestTimeout")]
    public async Task Patch_OnNotificationDeliverySettingsWithAnInvalidValue_ReturnsBadRequestAndWritesNothing(
        string url,
        string body,
        string fieldName
    ) => await AssertRejectedAsync(url, body, fieldName);

    /// <summary>
    ///     Accepts supported values for <c>initialRetryDelay</c>, <c>requestTimeout</c> in the
    ///     notification delivery settings.
    /// </summary>
    [Theory]
    [InlineData(NotificationDelivery, "{\"initialRetryDelay\":\"49.17:02:47.294\"}")]
    [InlineData(NotificationDelivery, "{\"requestTimeout\":\"24.20:31:23.647\"}")]
    public async Task Patch_OnNotificationDeliverySettingsAtABoundary_IsAccepted(
        string url,
        string body
    ) => await AssertAcceptedAsync(url, body);

    /// <summary>
    ///     Rejects invalid values for <c>allowedAlgorithms</c> in the dnssec policy settings and
    ///     preserves the runtime configuration.
    /// </summary>
    [Theory]
    [InlineData(DnssecPolicy, "{\"allowedAlgorithms\":\"ED25519\"}", "allowedAlgorithms")]
    [InlineData(DnssecPolicy, "{\"allowedAlgorithms\":[5]}", "allowedAlgorithms")]
    [InlineData(DnssecPolicy, "{\"allowedAlgorithms\":null}", "allowedAlgorithms")]
    [InlineData(DnssecPolicy, "{\"allowedAlgorithms\":[\"NotAnAlgorithm\"]}", "NotAnAlgorithm")]
    public async Task Patch_OnDnssecPolicySettingsWithAnInvalidValue_ReturnsBadRequestAndWritesNothing(
        string url,
        string body,
        string fieldName
    ) => await AssertRejectedAsync(url, body, fieldName);

    /// <summary>
    ///     Accepts supported values for <c>allowedAlgorithms</c> in the dnssec policy settings.
    /// </summary>
    [Theory]
    [InlineData(DnssecPolicy, "{\"allowedAlgorithms\":[\"ECDSAP256SHA256\"]}")]
    [InlineData(DnssecPolicy, "{\"allowedAlgorithms\":[]}")]
    public async Task Patch_OnDnssecPolicySettingsAtABoundary_IsAccepted(string url, string body) =>
        await AssertAcceptedAsync(url, body);

    /// <summary>
    ///     Rejects invalid values including <c>signatureValidityPeriod</c>,
    ///     <c>inceptionOffset</c>, <c>refreshBeforeExpiration</c> in the zone signing settings
    ///     and preserves the runtime configuration.
    /// </summary>
    [Theory]
    [InlineData(
        ZoneSigning,
        "{\"signatureValidityPeriod\":\"00:00:00\"}",
        "signatureValidityPeriod"
    )]
    [InlineData(
        ZoneSigning,
        "{\"signatureValidityPeriod\":\"36500.00:00:01\"}",
        "signatureValidityPeriod"
    )]
    [InlineData(ZoneSigning, "{\"inceptionOffset\":\"-00:00:01\"}", "inceptionOffset")]
    [InlineData(
        ZoneSigning,
        "{\"refreshBeforeExpiration\":\"00:00:00\"}",
        "refreshBeforeExpiration"
    )]
    [InlineData(ZoneSigning, "{\"pollInterval\":\"49.17:02:47.295\"}", "pollInterval")]
    [InlineData(ZoneSigning, "{\"pollInterval\":6}", "pollInterval")]
    public async Task Patch_OnZoneSigningSettingsWithAnInvalidValue_ReturnsBadRequestAndWritesNothing(
        string url,
        string body,
        string fieldName
    ) => await AssertRejectedAsync(url, body, fieldName);

    /// <summary>
    ///     Accepts supported values for <c>inceptionOffset</c>, <c>signatureValidityPeriod</c>,
    ///     <c>pollInterval</c> in the zone signing settings.
    /// </summary>
    [Theory]
    [InlineData(ZoneSigning, "{\"inceptionOffset\":\"00:00:00\"}")]
    [InlineData(ZoneSigning, "{\"signatureValidityPeriod\":\"36500.00:00:00\"}")]
    [InlineData(ZoneSigning, "{\"pollInterval\":\"49.17:02:47.294\"}")]
    public async Task Patch_OnZoneSigningSettingsAtABoundary_IsAccepted(string url, string body) =>
        await AssertAcceptedAsync(url, body);

    /// <summary>
    ///     Rejects invalid values including <c>enable</c>, <c>displayName</c>, <c>authority</c>
    ///     in the OIDC sso settings and preserves the runtime configuration.
    /// </summary>
    [Theory]
    [InlineData(OidcSso, "{\"enable\":\"yes\"}", "enable")]
    [InlineData(OidcSso, "{\"displayName\":5}", "displayName")]
    [InlineData(OidcSso, "{\"authority\":false}", "authority")]
    [InlineData(OidcSso, "{\"clientId\":null}", "clientId")]
    [InlineData(OidcSso, "{\"clientSecret\":5}", "clientSecret")]
    [InlineData(OidcSso, "{\"scopes\":\"openid\"}", "scopes")]
    [InlineData(OidcSso, "{\"scopes\":[5]}", "scopes")]
    [InlineData(OidcSso, "{\"scopes\":null}", "scopes")]
    [InlineData(OidcSso, "{\"scopes\":[\"profile\"]}", "openid")]
    public async Task Patch_OnOidcSsoSettingsWithAnInvalidValue_ReturnsBadRequestAndWritesNothing(
        string url,
        string body,
        string fieldName
    ) => await AssertRejectedAsync(url, body, fieldName);

    /// <summary>
    ///     Rejects invalid values for <c>recordsPerMessage</c> in the zone transfer settings and
    ///     preserves the runtime configuration.
    /// </summary>
    [Theory]
    [InlineData(ZoneTransfer, "{\"recordsPerMessage\":0}", "recordsPerMessage")]
    [InlineData(ZoneTransfer, "{\"recordsPerMessage\":\"10\"}", "recordsPerMessage")]
    [InlineData(ZoneTransfer, "{\"recordsPerMessage\":1.5}", "recordsPerMessage")]
    public async Task Patch_OnZoneTransferSettingsWithAnInvalidValue_ReturnsBadRequestAndWritesNothing(
        string url,
        string body,
        string fieldName
    ) => await AssertRejectedAsync(url, body, fieldName);

    /// <summary>
    ///     Accepts supported values for <c>recordsPerMessage</c> in the zone transfer settings.
    /// </summary>
    [Theory]
    [InlineData(ZoneTransfer, "{\"recordsPerMessage\":1}")]
    public async Task Patch_OnZoneTransferSettingsAtABoundary_IsAccepted(string url, string body) =>
        await AssertAcceptedAsync(url, body);

    /// <summary>
    ///     Rejects invalid values including <c>primaryPort</c>, <c>connectTimeout</c>,
    ///     <c>readTimeout</c> in the zone transfer client settings and preserves the runtime
    ///     configuration.
    /// </summary>
    [Theory]
    [InlineData(ZoneTransferClient, "{\"primaryPort\":0}", "primaryPort")]
    [InlineData(ZoneTransferClient, "{\"primaryPort\":65536}", "primaryPort")]
    [InlineData(ZoneTransferClient, "{\"primaryPort\":\"53\"}", "primaryPort")]
    [InlineData(ZoneTransferClient, "{\"connectTimeout\":\"00:00:00\"}", "connectTimeout")]
    [InlineData(ZoneTransferClient, "{\"readTimeout\":\"49.17:02:47.295\"}", "readTimeout")]
    [InlineData(ZoneTransferClient, "{\"soaQueryTimeout\":3}", "soaQueryTimeout")]
    public async Task Patch_OnZoneTransferClientSettingsWithAnInvalidValue_ReturnsBadRequestAndWritesNothing(
        string url,
        string body,
        string fieldName
    ) => await AssertRejectedAsync(url, body, fieldName);

    /// <summary>
    ///     Accepts supported values for <c>primaryPort</c>, <c>readTimeout</c> in the zone
    ///     transfer client settings.
    /// </summary>
    [Theory]
    [InlineData(ZoneTransferClient, "{\"primaryPort\":1}")]
    [InlineData(ZoneTransferClient, "{\"primaryPort\":65535}")]
    [InlineData(ZoneTransferClient, "{\"readTimeout\":\"49.17:02:47.294\"}")]
    public async Task Patch_OnZoneTransferClientSettingsAtABoundary_IsAccepted(
        string url,
        string body
    ) => await AssertAcceptedAsync(url, body);

    /// <summary>
    ///     Rejects invalid values including <c>smtpHost</c>, <c>smtpPort</c>, <c>useTls</c> in
    ///     the SMTP settings and preserves the runtime configuration.
    /// </summary>
    [Theory]
    [InlineData(Smtp, "{\"smtpHost\":5}", "smtpHost")]
    [InlineData(Smtp, "{\"smtpHost\":null}", "smtpHost")]
    [InlineData(Smtp, "{\"smtpPort\":0}", "smtpPort")]
    [InlineData(Smtp, "{\"smtpPort\":65536}", "smtpPort")]
    [InlineData(Smtp, "{\"smtpPort\":\"25\"}", "smtpPort")]
    [InlineData(Smtp, "{\"useTls\":\"yes\"}", "useTls")]
    [InlineData(Smtp, "{\"username\":5}", "username")]
    [InlineData(Smtp, "{\"password\":5}", "password")]
    [InlineData(Smtp, "{\"fromAddress\":5}", "fromAddress")]
    [InlineData(Smtp, "{\"fromDisplayName\":false}", "fromDisplayName")]
    [InlineData(Smtp, "{\"publicBaseUrl\":5}", "publicBaseUrl")]
    public async Task Patch_OnSmtpSettingsWithAnInvalidValue_ReturnsBadRequestAndWritesNothing(
        string url,
        string body,
        string fieldName
    ) => await AssertRejectedAsync(url, body, fieldName);

    /// <summary>
    ///     Accepts supported values for <c>smtpPort</c>, <c>username</c> in the SMTP settings.
    /// </summary>
    [Theory]
    [InlineData(Smtp, "{\"smtpPort\":1}")]
    [InlineData(Smtp, "{\"smtpPort\":65535}")]
    [InlineData(Smtp, "{\"username\":null}")]
    public async Task Patch_OnSmtpSettingsAtABoundary_IsAccepted(string url, string body) =>
        await AssertAcceptedAsync(url, body);

    /// <summary>
    ///     Rejects invalid values for <c>defaultFudgeSeconds</c> in the TSIG settings and
    ///     preserves the runtime configuration.
    /// </summary>
    [Theory]
    [InlineData(Tsig, "{\"defaultFudgeSeconds\":-1}", "defaultFudgeSeconds")]
    [InlineData(Tsig, "{\"defaultFudgeSeconds\":65536}", "defaultFudgeSeconds")]
    [InlineData(Tsig, "{\"defaultFudgeSeconds\":\"300\"}", "defaultFudgeSeconds")]
    public async Task Patch_OnTsigSettingsWithAnInvalidValue_ReturnsBadRequestAndWritesNothing(
        string url,
        string body,
        string fieldName
    ) => await AssertRejectedAsync(url, body, fieldName);

    /// <summary>
    ///     Accepts supported values for <c>defaultFudgeSeconds</c> in the TSIG settings.
    /// </summary>
    [Theory]
    [InlineData(Tsig, "{\"defaultFudgeSeconds\":0}")]
    [InlineData(Tsig, "{\"defaultFudgeSeconds\":65535}")]
    public async Task Patch_OnTsigSettingsAtABoundary_IsAccepted(string url, string body) =>
        await AssertAcceptedAsync(url, body);

    /// <summary>
    ///     Rejects invalid values for <c>enableAutomaticCheck</c>, <c>releaseFeedUrl</c>,
    ///     <c>checkInterval</c> in the self update settings and preserves the runtime
    ///     configuration.
    /// </summary>
    [Theory]
    [InlineData(SelfUpdate, "{\"enableAutomaticCheck\":\"yes\"}", "enableAutomaticCheck")]
    [InlineData(SelfUpdate, "{\"releaseFeedUrl\":5}", "releaseFeedUrl")]
    [InlineData(SelfUpdate, "{\"checkInterval\":\"00:00:00\"}", "checkInterval")]
    [InlineData(SelfUpdate, "{\"checkInterval\":\"36500.00:00:01\"}", "checkInterval")]
    [InlineData(SelfUpdate, "{\"checkInterval\":24}", "checkInterval")]
    public async Task Patch_OnSelfUpdateSettingsWithAnInvalidValue_ReturnsBadRequestAndWritesNothing(
        string url,
        string body,
        string fieldName
    ) => await AssertRejectedAsync(url, body, fieldName);

    /// <summary>
    ///     Accepts supported values for <c>releaseFeedUrl</c>, <c>checkInterval</c> in the self
    ///     update settings.
    /// </summary>
    [Theory]
    [InlineData(SelfUpdate, "{\"releaseFeedUrl\":null}")]
    [InlineData(SelfUpdate, "{\"checkInterval\":\"36500.00:00:00\"}")]
    public async Task Patch_OnSelfUpdateSettingsAtABoundary_IsAccepted(string url, string body) =>
        await AssertAcceptedAsync(url, body);

    private const string DhcpCore = "/api/dhcp-settings/core";
    private const string DhcpProtocol = "/api/dhcp-settings/protocol";
    private const string DhcpV6Protocol = "/api/dhcp-settings/dhcpv6-protocol";
    private const string DhcpRelay = "/api/dhcp-settings/relay";
    private const string DhcpV6Relay = "/api/dhcp-settings/dhcpv6-relay";
    private const string DhcpTftp = "/api/dhcp-settings/tftp";
    private const string DhcpRaProtocol = "/api/dhcp-settings/ra-protocol";
    private const string DhcpRa = "/api/dhcp-settings/ra";

    /// <summary>
    ///     Rejects invalid values for <c>serverIdentifierAddress</c>, <c>offerHoldDuration</c>,
    ///     <c>declinedAddressQuarantineDuration</c> in the DHCP core settings and preserves the
    ///     runtime configuration.
    /// </summary>
    [Theory]
    [InlineData(DhcpCore, "{\"serverIdentifierAddress\":5}", "serverIdentifierAddress")]
    [InlineData(DhcpCore, "{\"serverIdentifierAddress\":\"nope\"}", "not a valid IP address")]
    [InlineData(DhcpCore, "{\"offerHoldDuration\":\"00:00:00\"}", "offerHoldDuration")]
    [InlineData(DhcpCore, "{\"offerHoldDuration\":\"-00:00:01\"}", "offerHoldDuration")]
    [InlineData(DhcpCore, "{\"offerHoldDuration\":\"36500.00:00:01\"}", "offerHoldDuration")]
    [InlineData(DhcpCore, "{\"offerHoldDuration\":30}", "offerHoldDuration")]
    [InlineData(
        DhcpCore,
        "{\"declinedAddressQuarantineDuration\":\"00:00:00\"}",
        "declinedAddressQuarantineDuration"
    )]
    [InlineData(
        DhcpCore,
        "{\"declinedAddressQuarantineDuration\":true}",
        "declinedAddressQuarantineDuration"
    )]
    public async Task Patch_OnDhcpCoreSettingsWithAnInvalidValue_ReturnsBadRequestAndWritesNothing(
        string url,
        string body,
        string fieldName
    ) => await AssertRejectedAsync(url, body, fieldName);

    /// <summary>
    ///     Accepts supported values for <c>serverIdentifierAddress</c>, <c>offerHoldDuration</c>,
    ///     <c>declinedAddressQuarantineDuration</c> in the DHCP core settings.
    /// </summary>
    [Theory]
    [InlineData(DhcpCore, "{\"serverIdentifierAddress\":null}")]
    [InlineData(DhcpCore, "{\"offerHoldDuration\":\"00:00:00.001\"}")]
    [InlineData(DhcpCore, "{\"declinedAddressQuarantineDuration\":\"36500.00:00:00\"}")]
    public async Task Patch_OnDhcpCoreSettingsAtABoundary_IsAccepted(string url, string body) =>
        await AssertAcceptedAsync(url, body);

    /// <summary>
    ///     Rejects invalid values for <c>serverPort</c>, <c>clientPort</c>, <c>enable</c> in the
    ///     DHCP protocol settings and preserves the runtime configuration.
    /// </summary>
    [Theory]
    [InlineData(DhcpProtocol, "{\"serverPort\":0}", "serverPort")]
    [InlineData(DhcpProtocol, "{\"serverPort\":65536}", "serverPort")]
    [InlineData(DhcpProtocol, "{\"serverPort\":\"67\"}", "serverPort")]
    [InlineData(DhcpProtocol, "{\"clientPort\":0}", "clientPort")]
    [InlineData(DhcpProtocol, "{\"clientPort\":1.5}", "clientPort")]
    [InlineData(DhcpProtocol, "{\"enable\":\"yes\"}", "enable")]
    public async Task Patch_OnDhcpProtocolSettingsWithAnInvalidValue_ReturnsBadRequestAndWritesNothing(
        string url,
        string body,
        string fieldName
    ) => await AssertRejectedAsync(url, body, fieldName);

    /// <summary>
    ///     Accepts supported values for <c>serverPort</c>, <c>clientPort</c> in the DHCP protocol
    ///     settings.
    /// </summary>
    [Theory]
    [InlineData(DhcpProtocol, "{\"serverPort\":1}")]
    [InlineData(DhcpProtocol, "{\"serverPort\":65535}")]
    [InlineData(DhcpProtocol, "{\"clientPort\":65535}")]
    public async Task Patch_OnDhcpProtocolSettingsAtABoundary_IsAccepted(string url, string body) =>
        await AssertAcceptedAsync(url, body);

    /// <summary>
    ///     Rejects invalid values for <c>serverPort</c>, <c>clientPort</c>, <c>enable</c> in the
    ///     DHCPv6 protocol settings and preserves the runtime configuration.
    /// </summary>
    [Theory]
    [InlineData(DhcpV6Protocol, "{\"serverPort\":0}", "serverPort")]
    [InlineData(DhcpV6Protocol, "{\"serverPort\":65536}", "serverPort")]
    [InlineData(DhcpV6Protocol, "{\"serverPort\":\"67\"}", "serverPort")]
    [InlineData(DhcpV6Protocol, "{\"clientPort\":0}", "clientPort")]
    [InlineData(DhcpV6Protocol, "{\"clientPort\":1.5}", "clientPort")]
    [InlineData(DhcpV6Protocol, "{\"enable\":\"yes\"}", "enable")]
    public async Task Patch_OnDhcpV6ProtocolSettingsWithAnInvalidValue_ReturnsBadRequestAndWritesNothing(
        string url,
        string body,
        string fieldName
    ) => await AssertRejectedAsync(url, body, fieldName);

    /// <summary>
    ///     Accepts supported values for <c>serverPort</c>, <c>clientPort</c> in the DHCPv6
    ///     protocol settings.
    /// </summary>
    [Theory]
    [InlineData(DhcpV6Protocol, "{\"serverPort\":1}")]
    [InlineData(DhcpV6Protocol, "{\"serverPort\":65535}")]
    [InlineData(DhcpV6Protocol, "{\"clientPort\":1}")]
    public async Task Patch_OnDhcpV6ProtocolSettingsAtABoundary_IsAccepted(
        string url,
        string body
    ) => await AssertAcceptedAsync(url, body);

    /// <summary>
    ///     Rejects invalid values including <c>enable</c>, <c>upstreamServerAddresses</c>,
    ///     <c>upstreamServerPort</c> in the DHCP relay settings and preserves the runtime
    ///     configuration.
    /// </summary>
    [Theory]
    [InlineData(DhcpRelay, "{\"enable\":1}", "enable")]
    [InlineData(DhcpRelay, "{\"upstreamServerAddresses\":\"10.0.0.1\"}", "upstreamServerAddresses")]
    [InlineData(DhcpRelay, "{\"upstreamServerAddresses\":[5]}", "upstreamServerAddresses")]
    [InlineData(DhcpRelay, "{\"upstreamServerAddresses\":null}", "upstreamServerAddresses")]
    [InlineData(DhcpRelay, "{\"upstreamServerAddresses\":[\"::1\"]}", "IPv4 address")]
    [InlineData(DhcpRelay, "{\"upstreamServerPort\":0}", "upstreamServerPort")]
    [InlineData(DhcpRelay, "{\"upstreamServerPort\":65536}", "upstreamServerPort")]
    [InlineData(DhcpRelay, "{\"relayAgentAddress\":5}", "relayAgentAddress")]
    [InlineData(DhcpRelay, "{\"relayAgentAddress\":\"::1\"}", "IPv4 address")]
    [InlineData(DhcpRelay, "{\"relayAgentCircuitId\":5}", "relayAgentCircuitId")]
    [InlineData(DhcpRelay, "{\"relayAgentRemoteId\":true}", "relayAgentRemoteId")]
    public async Task Patch_OnDhcpRelaySettingsWithAnInvalidValue_ReturnsBadRequestAndWritesNothing(
        string url,
        string body,
        string fieldName
    ) => await AssertRejectedAsync(url, body, fieldName);

    /// <summary>
    ///     Accepts supported values for <c>upstreamServerAddresses</c>,
    ///     <c>upstreamServerPort</c>, <c>relayAgentAddress</c> in the DHCP relay settings.
    /// </summary>
    [Theory]
    [InlineData(DhcpRelay, "{\"upstreamServerAddresses\":[]}")]
    [InlineData(DhcpRelay, "{\"upstreamServerPort\":1}")]
    [InlineData(DhcpRelay, "{\"upstreamServerPort\":65535}")]
    [InlineData(DhcpRelay, "{\"relayAgentAddress\":null}")]
    public async Task Patch_OnDhcpRelaySettingsAtABoundary_IsAccepted(string url, string body) =>
        await AssertAcceptedAsync(url, body);

    /// <summary>
    ///     Rejects invalid values including <c>enable</c>, <c>upstreamServerAddresses</c>,
    ///     <c>upstreamServerPort</c> in the DHCPv6 relay settings and preserves the runtime
    ///     configuration.
    /// </summary>
    [Theory]
    [InlineData(DhcpV6Relay, "{\"enable\":1}", "enable")]
    [InlineData(DhcpV6Relay, "{\"upstreamServerAddresses\":\"::1\"}", "upstreamServerAddresses")]
    [InlineData(DhcpV6Relay, "{\"upstreamServerAddresses\":[5]}", "upstreamServerAddresses")]
    [InlineData(DhcpV6Relay, "{\"upstreamServerAddresses\":[\"10.0.0.1\"]}", "IPv6 address")]
    [InlineData(DhcpV6Relay, "{\"upstreamServerPort\":0}", "upstreamServerPort")]
    [InlineData(DhcpV6Relay, "{\"upstreamServerPort\":\"547\"}", "upstreamServerPort")]
    [InlineData(DhcpV6Relay, "{\"relayLinkAddress\":5}", "relayLinkAddress")]
    [InlineData(DhcpV6Relay, "{\"relayLinkAddress\":\"10.0.0.1\"}", "IPv6 address")]
    [InlineData(DhcpV6Relay, "{\"interfaceId\":5}", "interfaceId")]
    public async Task Patch_OnDhcpV6RelaySettingsWithAnInvalidValue_ReturnsBadRequestAndWritesNothing(
        string url,
        string body,
        string fieldName
    ) => await AssertRejectedAsync(url, body, fieldName);

    /// <summary>
    ///     Accepts supported values including <c>upstreamServerAddresses</c>,
    ///     <c>upstreamServerPort</c>, <c>relayLinkAddress</c> in the DHCPv6 relay settings.
    /// </summary>
    [Theory]
    [InlineData(DhcpV6Relay, "{\"upstreamServerAddresses\":[]}")]
    [InlineData(DhcpV6Relay, "{\"upstreamServerPort\":65535}")]
    [InlineData(DhcpV6Relay, "{\"relayLinkAddress\":null}")]
    [InlineData(DhcpV6Relay, "{\"interfaceId\":null}")]
    public async Task Patch_OnDhcpV6RelaySettingsAtABoundary_IsAccepted(string url, string body) =>
        await AssertAcceptedAsync(url, body);

    /// <summary>
    ///     Rejects invalid values including <c>enable</c>, <c>port</c>, <c>rootDirectory</c> in
    ///     the DHCP TFTP settings and preserves the runtime configuration.
    /// </summary>
    [Theory]
    [InlineData(DhcpTftp, "{\"enable\":\"yes\"}", "enable")]
    [InlineData(DhcpTftp, "{\"port\":0}", "port")]
    [InlineData(DhcpTftp, "{\"port\":65536}", "port")]
    [InlineData(DhcpTftp, "{\"rootDirectory\":5}", "rootDirectory")]
    [InlineData(DhcpTftp, "{\"retransmitTimeoutSeconds\":0}", "retransmitTimeoutSeconds")]
    [InlineData(DhcpTftp, "{\"retransmitTimeoutSeconds\":-1}", "retransmitTimeoutSeconds")]
    [InlineData(DhcpTftp, "{\"retransmitTimeoutSeconds\":\"5\"}", "retransmitTimeoutSeconds")]
    [InlineData(DhcpTftp, "{\"retransmitTimeoutSeconds\":4294967.295}", "retransmitTimeoutSeconds")]
    [InlineData(DhcpTftp, "{\"maxRetransmissions\":0}", "maxRetransmissions")]
    [InlineData(DhcpTftp, "{\"maxRetransmissions\":\"3\"}", "maxRetransmissions")]
    [InlineData(DhcpTftp, "{\"maxConcurrentTransfers\":0}", "maxConcurrentTransfers")]
    public async Task Patch_OnDhcpTftpSettingsWithAnInvalidValue_ReturnsBadRequestAndWritesNothing(
        string url,
        string body,
        string fieldName
    ) => await AssertRejectedAsync(url, body, fieldName);

    /// <summary>
    ///     Accepts supported values including <c>port</c>, <c>rootDirectory</c>,
    ///     <c>retransmitTimeoutSeconds</c> in the DHCP TFTP settings.
    /// </summary>
    [Theory]
    [InlineData(DhcpTftp, "{\"port\":1}")]
    [InlineData(DhcpTftp, "{\"port\":65535}")]
    [InlineData(DhcpTftp, "{\"rootDirectory\":null}")]
    [InlineData(DhcpTftp, "{\"retransmitTimeoutSeconds\":0.001}")]
    [InlineData(DhcpTftp, "{\"retransmitTimeoutSeconds\":4294967.294}")]
    [InlineData(DhcpTftp, "{\"maxRetransmissions\":1}")]
    [InlineData(DhcpTftp, "{\"maxConcurrentTransfers\":1}")]
    public async Task Patch_OnDhcpTftpSettingsAtABoundary_IsAccepted(string url, string body) =>
        await AssertAcceptedAsync(url, body);

    /// <summary>
    ///     Rejects invalid values for <c>enable</c>, <c>minRouterAdvertisementInterval</c>,
    ///     <c>maxRouterAdvertisementInterval</c> in the DHCP RA protocol settings and preserves
    ///     the runtime configuration.
    /// </summary>
    [Theory]
    [InlineData(DhcpRaProtocol, "{\"enable\":\"yes\"}", "enable")]
    [InlineData(
        DhcpRaProtocol,
        "{\"minRouterAdvertisementInterval\":\"00:00:00\"}",
        "minRouterAdvertisementInterval"
    )]
    [InlineData(
        DhcpRaProtocol,
        "{\"minRouterAdvertisementInterval\":\"36500.00:00:01\"}",
        "minRouterAdvertisementInterval"
    )]
    [InlineData(
        DhcpRaProtocol,
        "{\"minRouterAdvertisementInterval\":3}",
        "minRouterAdvertisementInterval"
    )]
    [InlineData(
        DhcpRaProtocol,
        "{\"minRouterAdvertisementInterval\":\"00:00:02\"}",
        "minRouterAdvertisementInterval"
    )]
    [InlineData(
        DhcpRaProtocol,
        "{\"maxRouterAdvertisementInterval\":\"00:00:03\"}",
        "maxRouterAdvertisementInterval"
    )]
    [InlineData(
        DhcpRaProtocol,
        "{\"maxRouterAdvertisementInterval\":\"18:12:16\"}",
        "maxRouterAdvertisementInterval"
    )]
    [InlineData(
        DhcpRaProtocol,
        "{\"maxRouterAdvertisementInterval\":null}",
        "maxRouterAdvertisementInterval"
    )]
    [InlineData(
        DhcpRaProtocol,
        "{\"minRouterAdvertisementInterval\":\"00:09:00\"}",
        "minRouterAdvertisementInterval"
    )]
    public async Task Patch_OnDhcpRaProtocolSettingsWithAnInvalidValue_ReturnsBadRequestAndWritesNothing(
        string url,
        string body,
        string fieldName
    ) => await AssertRejectedAsync(url, body, fieldName);

    /// <summary>
    ///     Accepts supported values for <c>minRouterAdvertisementInterval</c>,
    ///     <c>maxRouterAdvertisementInterval</c> in the DHCP RA protocol settings.
    /// </summary>
    [Theory]
    [InlineData(
        DhcpRaProtocol,
        "{\"minRouterAdvertisementInterval\":\"00:00:03\",\"maxRouterAdvertisementInterval\":\"00:00:04\"}"
    )]
    [InlineData(DhcpRaProtocol, "{\"maxRouterAdvertisementInterval\":\"18:12:15\"}")]
    public async Task Patch_OnDhcpRaProtocolSettingsAtABoundary_IsAccepted(
        string url,
        string body
    ) => await AssertAcceptedAsync(url, body);

    /// <summary>
    ///     Rejects invalid values including <c>managedAddressConfiguration</c>,
    ///     <c>otherConfiguration</c>, <c>routerLifetime</c> in the DHCP RA settings and preserves
    ///     the runtime configuration.
    /// </summary>
    [Theory]
    [InlineData(DhcpRa, "{\"managedAddressConfiguration\":1}", "managedAddressConfiguration")]
    [InlineData(DhcpRa, "{\"otherConfiguration\":\"x\"}", "otherConfiguration")]
    [InlineData(DhcpRa, "{\"routerLifetime\":\"-00:00:01\"}", "routerLifetime")]
    [InlineData(DhcpRa, "{\"routerLifetime\":\"18:12:16\"}", "routerLifetime")]
    [InlineData(DhcpRa, "{\"routerLifetime\":5}", "routerLifetime")]
    [InlineData(DhcpRa, "{\"currentHopLimit\":-1}", "currentHopLimit")]
    [InlineData(DhcpRa, "{\"currentHopLimit\":256}", "currentHopLimit")]
    [InlineData(DhcpRa, "{\"currentHopLimit\":\"64\"}", "currentHopLimit")]
    [InlineData(DhcpRa, "{\"reachableTime\":\"01:00:00.001\"}", "reachableTime")]
    [InlineData(DhcpRa, "{\"reachableTime\":false}", "reachableTime")]
    [InlineData(DhcpRa, "{\"retransTimer\":\"49.17:02:47.296\"}", "retransTimer")]
    [InlineData(DhcpRa, "{\"retransTimer\":\"-00:00:01\"}", "retransTimer")]
    [InlineData(DhcpRa, "{\"linkMtu\":1279}", "linkMtu")]
    [InlineData(DhcpRa, "{\"linkMtu\":\"1500\"}", "linkMtu")]
    [InlineData(DhcpRa, "{\"linkMtu\":1.5}", "linkMtu")]
    [InlineData(DhcpRa, "{\"recursiveDnsServers\":\"2001:db8::1\"}", "recursiveDnsServers")]
    [InlineData(DhcpRa, "{\"recursiveDnsServers\":[5]}", "recursiveDnsServers")]
    [InlineData(DhcpRa, "{\"recursiveDnsServers\":[\"10.0.0.1\"]}", "10.0.0.1")]
    [InlineData(DhcpRa, "{\"recursiveDnsServers\":null}", "recursiveDnsServers")]
    [InlineData(
        DhcpRa,
        "{\"recursiveDnsServerLifetime\":\"-00:00:01\"}",
        "recursiveDnsServerLifetime"
    )]
    [InlineData(DhcpRa, "{\"recursiveDnsServerLifetime\":1800}", "recursiveDnsServerLifetime")]
    [InlineData(DhcpRa, "{\"dnsSearchListDomains\":[5]}", "dnsSearchListDomains")]
    [InlineData(DhcpRa, "{\"dnsSearchListDomains\":\"example.com\"}", "dnsSearchListDomains")]
    [InlineData(DhcpRa, "{\"dnsSearchListLifetime\":\"36500.00:00:01\"}", "dnsSearchListLifetime")]
    [InlineData(DhcpRa, "{\"routes\":{}}", "routes")]
    [InlineData(DhcpRa, "{\"routes\":[5]}", "routes[0]")]
    [InlineData(DhcpRa, "{\"routes\":[{}]}", "prefixLength")]
    [InlineData(DhcpRa, "{\"routes\":[{\"prefixLength\":129}]}", "routes[0].prefixLength")]
    [InlineData(DhcpRa, "{\"routes\":[{\"prefixLength\":\"64\"}]}", "routes[0].prefixLength")]
    [InlineData(DhcpRa, "{\"routes\":[{\"prefixLength\":64,\"prefix\":5}]}", "routes[0].prefix")]
    [InlineData(
        DhcpRa,
        "{\"routes\":[{\"prefixLength\":0,\"preference\":5}]}",
        "routes[0].preference"
    )]
    [InlineData(
        DhcpRa,
        "{\"routes\":[{\"prefixLength\":0,\"preference\":\"Urgent\"}]}",
        "routes[0].preference"
    )]
    [InlineData(
        DhcpRa,
        "{\"routes\":[{\"prefixLength\":0,\"routeLifetime\":5}]}",
        "routes[0].routeLifetime"
    )]
    [InlineData(
        DhcpRa,
        "{\"routes\":[{\"prefixLength\":0,\"routeLifetime\":\"-00:00:01\"}]}",
        "routes[0].routeLifetime"
    )]
    [InlineData(DhcpRa, "{\"interfaceOverrides\":{}}", "interfaceOverrides")]
    [InlineData(DhcpRa, "{\"interfaceOverrides\":[5]}", "interfaceOverrides[0]")]
    [InlineData(DhcpRa, "{\"interfaceOverrides\":[{}]}", "interfaceName")]
    [InlineData(
        DhcpRa,
        "{\"interfaceOverrides\":[{\"interfaceName\":5}]}",
        "interfaceOverrides[0].interfaceName"
    )]
    [InlineData(
        DhcpRa,
        "{\"interfaceOverrides\":[{\"interfaceName\":\"eth0\",\"exclude\":\"yes\"}]}",
        "interfaceOverrides[0].exclude"
    )]
    [InlineData(
        DhcpRa,
        "{\"interfaceOverrides\":[{\"interfaceName\":\"eth0\",\"managedAddressConfiguration\":1}]}",
        "interfaceOverrides[0].managedAddressConfiguration"
    )]
    [InlineData(
        DhcpRa,
        "{\"interfaceOverrides\":[{\"interfaceName\":\"eth0\",\"routerLifetime\":5}]}",
        "interfaceOverrides[0].routerLifetime"
    )]
    [InlineData(
        DhcpRa,
        "{\"interfaceOverrides\":[{\"interfaceName\":\"eth0\",\"routerLifetime\":\"18:12:16\"}]}",
        "routerLifetime"
    )]
    [InlineData(
        DhcpRa,
        "{\"interfaceOverrides\":[{\"interfaceName\":\"eth0\",\"currentHopLimit\":256}]}",
        "interfaceOverrides[0].currentHopLimit"
    )]
    [InlineData(
        DhcpRa,
        "{\"interfaceOverrides\":[{\"interfaceName\":\"eth0\",\"currentHopLimit\":\"1\"}]}",
        "interfaceOverrides[0].currentHopLimit"
    )]
    [InlineData(
        DhcpRa,
        "{\"interfaceOverrides\":[{\"interfaceName\":\"eth0\",\"linkMtu\":100}]}",
        "linkMtu"
    )]
    [InlineData(
        DhcpRa,
        "{\"interfaceOverrides\":[{\"interfaceName\":\"eth0\",\"linkMtu\":\"1500\"}]}",
        "interfaceOverrides[0].linkMtu"
    )]
    [InlineData(
        DhcpRa,
        "{\"interfaceOverrides\":[{\"interfaceName\":\"eth0\",\"recursiveDnsServers\":\"x\"}]}",
        "interfaceOverrides[0].recursiveDnsServers"
    )]
    [InlineData(
        DhcpRa,
        "{\"interfaceOverrides\":[{\"interfaceName\":\"eth0\",\"recursiveDnsServers\":[5]}]}",
        "interfaceOverrides[0].recursiveDnsServers"
    )]
    [InlineData(
        DhcpRa,
        "{\"interfaceOverrides\":[{\"interfaceName\":\"eth0\",\"dnsSearchListDomains\":[5]}]}",
        "interfaceOverrides[0].dnsSearchListDomains"
    )]
    [InlineData(
        DhcpRa,
        "{\"interfaceOverrides\":[{\"interfaceName\":\"eth0\",\"dnsSearchListLifetime\":false}]}",
        "interfaceOverrides[0].dnsSearchListLifetime"
    )]
    public async Task Patch_OnDhcpRaSettingsWithAnInvalidValue_ReturnsBadRequestAndWritesNothing(
        string url,
        string body,
        string fieldName
    ) => await AssertRejectedAsync(url, body, fieldName);

    /// <summary>
    ///     Accepts supported values including <c>routerLifetime</c>, <c>currentHopLimit</c>,
    ///     <c>reachableTime</c> in the DHCP RA settings.
    /// </summary>
    [Theory]
    [InlineData(DhcpRa, "{\"routerLifetime\":\"00:00:00\"}")]
    [InlineData(DhcpRa, "{\"routerLifetime\":\"18:12:15\"}")]
    [InlineData(DhcpRa, "{\"currentHopLimit\":0}")]
    [InlineData(DhcpRa, "{\"currentHopLimit\":255}")]
    [InlineData(DhcpRa, "{\"reachableTime\":\"00:00:00\"}")]
    [InlineData(DhcpRa, "{\"reachableTime\":\"01:00:00\"}")]
    [InlineData(DhcpRa, "{\"retransTimer\":\"49.17:02:47.295\"}")]
    [InlineData(DhcpRa, "{\"linkMtu\":1280}")]
    [InlineData(DhcpRa, "{\"linkMtu\":null}")]
    [InlineData(DhcpRa, "{\"recursiveDnsServers\":[]}")]
    [InlineData(DhcpRa, "{\"recursiveDnsServerLifetime\":\"36500.00:00:00\"}")]
    [InlineData(DhcpRa, "{\"dnsSearchListDomains\":[]}")]
    [InlineData(DhcpRa, "{\"dnsSearchListLifetime\":\"00:00:00\"}")]
    [InlineData(DhcpRa, "{\"routes\":[]}")]
    [InlineData(DhcpRa, "{\"routes\":[{\"prefixLength\":0}]}")]
    [InlineData(
        DhcpRa,
        "{\"routes\":[{\"prefixLength\":128,\"prefix\":\"2001:db8::1\",\"preference\":\"low\",\"routeLifetime\":\"00:00:00\"}]}"
    )]
    [InlineData(
        DhcpRa,
        "{\"routes\":[{\"prefixLength\":0,\"preference\":null,\"routeLifetime\":null}]}"
    )]
    [InlineData(DhcpRa, "{\"interfaceOverrides\":[]}")]
    [InlineData(DhcpRa, "{\"interfaceOverrides\":[{\"interfaceName\":\"eth0\",\"exclude\":true}]}")]
    [InlineData(
        DhcpRa,
        "{\"interfaceOverrides\":[{\"interfaceName\":\"eth0\",\"routerLifetime\":null,\"currentHopLimit\":null,\"linkMtu\":1280,\"managedAddressConfiguration\":false}]}"
    )]
    public async Task Patch_OnDhcpRaSettingsAtABoundary_IsAccepted(string url, string body) =>
        await AssertAcceptedAsync(url, body);

    private const string HostsFiles = "/api/hosts-files-settings";

    /// <summary>Rejects invalid hosts-file settings without changing the runtime file.</summary>
    [Theory]
    [InlineData(HostsFiles, """{"paths":"invalid"}""", "paths")]
    [InlineData(HostsFiles, """{"paths":[null]}""", "paths")]
    [InlineData(HostsFiles, """{"expandDomain":"-bad.example"}""", "expandDomain")]
    [InlineData(HostsFiles, """{"timeToLiveSeconds":0}""", "timeToLiveSeconds")]
    [InlineData(HostsFiles, """{"timeToLiveSeconds":86401}""", "timeToLiveSeconds")]
    [InlineData(HostsFiles, """{"pollInterval":"00:00:00.999"}""", "pollInterval")]
    [InlineData(HostsFiles, """{"pollInterval":"1.00:00:00.001"}""", "pollInterval")]
    public async Task Patch_OnHostsFilesSettingsWithAnInvalidValue_ReturnsBadRequestAndWritesNothing(
        string url,
        string body,
        string fieldName
    ) => await AssertRejectedAsync(url, body, fieldName);

    /// <summary>Accepts the documented minimum and maximum values for hosts-file settings.</summary>
    [Theory]
    [InlineData(
        HostsFiles,
        """{"timeToLiveSeconds":1,"pollInterval":"00:00:01","expandDomain":""}"""
    )]
    [InlineData(
        HostsFiles,
        """{"timeToLiveSeconds":86400,"pollInterval":"1.00:00:00","expandDomain":"lan.example"}"""
    )]
    public async Task Patch_OnHostsFilesSettingsAtABoundary_IsAccepted(string url, string body) =>
        await AssertAcceptedAsync(url, body);
}
