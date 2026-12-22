using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Web.Models;

// Define our namespace.
namespace Ninlil.Web.Tests;

/// <summary>
///     This class covers the zone and record endpoints over HTTP on the shared in-process host,
///     signed in as the bootstrap administrator: creating a zone, giving it its SOA record, adding
///     an ordinary record and editing it with PUT (full replace) and PATCH (RFC 7396 merge patch),
///     the per-zone CAA settings, and deleting a record and the zone. A record must keep its
///     identifier through a PUT or PATCH, which is the contract of
///     <c>IZoneUpdateService.ApplyRecordEditAsync</c> that the API relies on. Changing a record's
///     type to or from SOA, or renaming the SOA, through PUT or PATCH is refused with 409 and
///     leaves the zone able to take new records. A zone whose <c>tsigKeyName</c>
///     names a cluster key (saved directly through the repository) is rejected with 400 on create,
///     PUT and PATCH, while an ordinary key's name is accepted. The per-zone
///     <c>updateTsigKeyNames</c> and <c>transferTsigKeyNames</c> lists round-trip through create,
///     GET, PUT and PATCH, are stored lowercase without duplicates, and reject a cluster key or a
///     malformed name with 400; a name that matches no key is accepted. The GSS-TSIG and unsigned
///     update and aging fields round-trip and survive a PUT that omits them. The scavenging
///     endpoint protects static records and requires write permission for the zone.
/// </summary>
[Collection(WebTestCollection.Name)]
public class ZoneAndRecordCrudTests(NinlilDnsWebApplicationFactory factory)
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
    ///     Exercises the zone and record REST lifecycle, including duplicate names and persisted
    ///     edits.
    /// </summary>
    [Fact]
    public async Task ZoneAndRecordLifecycle_CreateEditAndDelete_WorksEndToEnd()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();
        string zoneName = $"crud-{Guid.NewGuid():N}.example.com";

        // Create the zone, which has no records yet.
        HttpResponseMessage createZoneResponse = await client.PostAsJsonAsync(
            "/api/zones",
            new { name = zoneName, type = "Primary" }
        );
        Assert.Equal(HttpStatusCode.Created, createZoneResponse.StatusCode);
        ZoneDetail zone = await createZoneResponse.Content.ReadFromJsonAsync<ZoneDetail>();
        Assert.Equal(zoneName, zone.Name);

        // Creating a second zone with the same name must be rejected.
        HttpResponseMessage duplicateZoneResponse = await client.PostAsJsonAsync(
            "/api/zones",
            new { name = zoneName, type = "Primary" }
        );
        Assert.Equal(HttpStatusCode.Conflict, duplicateZoneResponse.StatusCode);

        // An ordinary record cannot be created before the zone has an SOA.
        HttpResponseMessage prematureRecordResponse = await client.PostAsJsonAsync(
            $"/api/zones/{zone.Id}/records",
            new
            {
                name = $"www.{zoneName}",
                type = "A",
                timeToLiveSeconds = 300,
                data = new { address = "192.0.2.10" },
            }
        );
        Assert.Equal(HttpStatusCode.BadRequest, prematureRecordResponse.StatusCode);

        // Give the zone its SOA record.
        HttpResponseMessage createSoaResponse = await client.PostAsJsonAsync(
            $"/api/zones/{zone.Id}/records",
            new
            {
                name = zoneName,
                type = "SOA",
                timeToLiveSeconds = 3600,
                data = new
                {
                    primaryNameServer = $"ns1.{zoneName}",
                    responsiblePersonMailbox = $"admin.{zoneName}",
                    serial = 100,
                    refreshSeconds = 3600,
                    retrySeconds = 600,
                    expireSeconds = 604800,
                    minimumTtlSeconds = 300,
                },
            }
        );
        Assert.Equal(HttpStatusCode.Created, createSoaResponse.StatusCode);

        // A second SOA record must be rejected; a zone has exactly one.
        HttpResponseMessage secondSoaResponse = await client.PostAsJsonAsync(
            $"/api/zones/{zone.Id}/records",
            new
            {
                name = zoneName,
                type = "SOA",
                timeToLiveSeconds = 3600,
                data = new
                {
                    primaryNameServer = $"ns1.{zoneName}",
                    responsiblePersonMailbox = $"admin.{zoneName}",
                    serial = 1,
                    refreshSeconds = 3600,
                    retrySeconds = 600,
                    expireSeconds = 604800,
                    minimumTtlSeconds = 300,
                },
            }
        );
        Assert.Equal(HttpStatusCode.Conflict, secondSoaResponse.StatusCode);

        // Add an ordinary A record.
        HttpResponseMessage createARecordResponse = await client.PostAsJsonAsync(
            $"/api/zones/{zone.Id}/records",
            new
            {
                name = $"www.{zoneName}",
                type = "A",
                timeToLiveSeconds = 300,
                data = new { address = "192.0.2.10" },
            }
        );
        Assert.Equal(HttpStatusCode.Created, createARecordResponse.StatusCode);
        RecordDetail aRecord =
            await createARecordResponse.Content.ReadFromJsonAsync<RecordDetail>();
        Assert.Equal("192.0.2.10", aRecord.Data.GetProperty("address").GetString());

        // Listing must show both records.
        HttpResponseMessage listRecordsResponse = await client.GetAsync(
            $"/api/zones/{zone.Id}/records"
        );
        listRecordsResponse.EnsureSuccessStatusCode();
        PagedResult<RecordDetail> recordsPage = await listRecordsResponse.Content.ReadFromJsonAsync<
            PagedResult<RecordDetail>
        >();
        Assert.Equal(2, recordsPage.TotalCount);

        // PUT replaces the A record's content and keeps its identifier.
        HttpResponseMessage replaceResponse = await client.PutAsJsonAsync(
            $"/api/zones/{zone.Id}/records/{aRecord.Id}",
            new
            {
                name = $"www.{zoneName}",
                type = "A",
                timeToLiveSeconds = 600,
                data = new { address = "192.0.2.20" },
            }
        );
        Assert.Equal(HttpStatusCode.NoContent, replaceResponse.StatusCode);

        HttpResponseMessage afterReplaceResponse = await client.GetAsync(
            $"/api/zones/{zone.Id}/records/{aRecord.Id}"
        );
        RecordDetail replacedRecord =
            await afterReplaceResponse.Content.ReadFromJsonAsync<RecordDetail>();
        Assert.Equal(aRecord.Id, replacedRecord.Id);
        Assert.Equal(600u, replacedRecord.TimeToLiveSeconds);
        Assert.Equal("192.0.2.20", replacedRecord.Data.GetProperty("address").GetString());

        // PATCH via JSON Merge Patch only touches the field it names.
        HttpResponseMessage patchResponse = await client.SendAsync(
            PatchRequest(
                $"/api/zones/{zone.Id}/records/{aRecord.Id}",
                new { comments = "patched via merge patch" }
            )
        );
        Assert.Equal(HttpStatusCode.NoContent, patchResponse.StatusCode);

        HttpResponseMessage afterPatchResponse = await client.GetAsync(
            $"/api/zones/{zone.Id}/records/{aRecord.Id}"
        );
        RecordDetail patchedRecord =
            await afterPatchResponse.Content.ReadFromJsonAsync<RecordDetail>();
        Assert.Equal("patched via merge patch", patchedRecord.Comments);
        // The field the patch did not name must be unchanged.
        Assert.Equal("192.0.2.20", patchedRecord.Data.GetProperty("address").GetString());

        // The zone's metadata can be merge-patched too.
        HttpResponseMessage zonePatchResponse = await client.SendAsync(
            PatchRequest($"/api/zones/{zone.Id}", new { comments = "zone-level note" })
        );
        Assert.Equal(HttpStatusCode.NoContent, zonePatchResponse.StatusCode);

        HttpResponseMessage afterZonePatchResponse = await client.GetAsync($"/api/zones/{zone.Id}");
        ZoneDetail patchedZone =
            await afterZonePatchResponse.Content.ReadFromJsonAsync<ZoneDetail>();
        Assert.Equal("zone-level note", patchedZone.Comments);
        Assert.Equal(zoneName, patchedZone.Name);

        // The zone's SOA record cannot be deleted directly.
        HttpResponseMessage soaRecordsResponse = await client.GetAsync(
            $"/api/zones/{zone.Id}/records"
        );
        PagedResult<RecordDetail> allRecords = await soaRecordsResponse.Content.ReadFromJsonAsync<
            PagedResult<RecordDetail>
        >();
        RecordDetail soaRecord = allRecords.Items.Single(record =>
            record.Type == Ninlil.Dns.Common.Enum.DnsResourceRecordTypeEnum.Soa
        );

        HttpResponseMessage deleteSoaResponse = await client.DeleteAsync(
            $"/api/zones/{zone.Id}/records/{soaRecord.Id}"
        );
        Assert.Equal(HttpStatusCode.Conflict, deleteSoaResponse.StatusCode);

        // An edit cannot turn an ordinary record into an SOA...
        string aRecordUrl = $"/api/zones/{zone.Id}/records/{aRecord.Id}";
        object soaData = new
        {
            primaryNameServer = $"ns1.{zoneName}",
            responsiblePersonMailbox = $"admin.{zoneName}",
            serial = 1,
            refreshSeconds = 3600,
            retrySeconds = 600,
            expireSeconds = 604800,
            minimumTtlSeconds = 300,
        };
        HttpResponseMessage putAsSoaResponse = await client.PutAsJsonAsync(
            aRecordUrl,
            new
            {
                name = aRecord.Name,
                type = "SOA",
                timeToLiveSeconds = 300,
                data = soaData,
            }
        );
        Assert.Equal(HttpStatusCode.Conflict, putAsSoaResponse.StatusCode);

        HttpResponseMessage patchAsSoaResponse = await client.SendAsync(
            PatchRequest(aRecordUrl, new { type = "SOA", data = soaData })
        );
        Assert.Equal(HttpStatusCode.Conflict, patchAsSoaResponse.StatusCode);

        RecordDetail unchangedARecord = await (
            await client.GetAsync(aRecordUrl)
        ).Content.ReadFromJsonAsync<RecordDetail>();
        Assert.Equal(Ninlil.Dns.Common.Enum.DnsResourceRecordTypeEnum.A, unchangedARecord.Type);

        // ...nor the SOA into another type, nor rename the SOA.
        string soaUrl = $"/api/zones/{zone.Id}/records/{soaRecord.Id}";
        HttpResponseMessage putSoaAsAResponse = await client.PutAsJsonAsync(
            soaUrl,
            new
            {
                name = soaRecord.Name,
                type = "A",
                timeToLiveSeconds = 300,
                data = new { address = "192.0.2.99" },
            }
        );
        Assert.Equal(HttpStatusCode.Conflict, putSoaAsAResponse.StatusCode);

        HttpResponseMessage patchSoaAsAResponse = await client.SendAsync(
            PatchRequest(soaUrl, new { type = "A", data = new { address = "192.0.2.99" } })
        );
        Assert.Equal(HttpStatusCode.Conflict, patchSoaAsAResponse.StatusCode);

        HttpResponseMessage renameSoaResponse = await client.SendAsync(
            PatchRequest(soaUrl, new { name = $"sub.{zoneName}" })
        );
        Assert.Equal(HttpStatusCode.Conflict, renameSoaResponse.StatusCode);

        RecordDetail unchangedSoa = await (
            await client.GetAsync(soaUrl)
        ).Content.ReadFromJsonAsync<RecordDetail>();
        Assert.Equal(Ninlil.Dns.Common.Enum.DnsResourceRecordTypeEnum.Soa, unchangedSoa.Type);
        Assert.Equal(soaRecord.Name, unchangedSoa.Name);

        // The SOA is intact, so the zone still accepts a new record.
        HttpResponseMessage laterAddResponse = await client.PostAsJsonAsync(
            $"/api/zones/{zone.Id}/records",
            new
            {
                name = $"later.{zoneName}",
                type = "A",
                timeToLiveSeconds = 300,
                data = new { address = "192.0.2.77" },
            }
        );
        Assert.Equal(HttpStatusCode.Created, laterAddResponse.StatusCode);

        // Deleting the ordinary A record works and is reflected immediately.
        HttpResponseMessage deleteARecordResponse = await client.DeleteAsync(
            $"/api/zones/{zone.Id}/records/{aRecord.Id}"
        );
        Assert.Equal(HttpStatusCode.NoContent, deleteARecordResponse.StatusCode);

        HttpResponseMessage afterDeleteResponse = await client.GetAsync(
            $"/api/zones/{zone.Id}/records/{aRecord.Id}"
        );
        Assert.Equal(HttpStatusCode.NotFound, afterDeleteResponse.StatusCode);

        // Deleting the zone removes it. (Removal of its SOA record is not checked.)
        HttpResponseMessage deleteZoneResponse = await client.DeleteAsync($"/api/zones/{zone.Id}");
        Assert.Equal(HttpStatusCode.NoContent, deleteZoneResponse.StatusCode);

        HttpResponseMessage afterDeleteZoneResponse = await client.GetAsync(
            $"/api/zones/{zone.Id}"
        );
        Assert.Equal(HttpStatusCode.NotFound, afterDeleteZoneResponse.StatusCode);
    }

    /// <summary>
    ///     Preserves unset zone-level CAA values as null so they can inherit server defaults.
    /// </summary>
    [Fact]
    public async Task Zone_WithCaaSettingsUnset_RoundTripsNullAndDoesNotInventADefault()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();
        string zoneName = $"caa-unset-{Guid.NewGuid():N}.example.com";

        HttpResponseMessage createZoneResponse = await client.PostAsJsonAsync(
            "/api/zones",
            new { name = zoneName, type = "Primary" }
        );
        Assert.Equal(HttpStatusCode.Created, createZoneResponse.StatusCode);
        ZoneDetail zone = await createZoneResponse.Content.ReadFromJsonAsync<ZoneDetail>();

        // A zone that never set either field must return null (inherit the global
        // CaaAutoManagementOptions default), not a value stored in the entity; only
        // CaaRecordReconciliationService resolves the inheritance.
        Assert.Null(zone.AutoManageCaaRecords);
        Assert.Null(zone.CaaIssuerDomain);

        HttpResponseMessage getResponse = await client.GetAsync($"/api/zones/{zone.Id}");
        ZoneDetail fetched = await getResponse.Content.ReadFromJsonAsync<ZoneDetail>();
        Assert.Null(fetched.AutoManageCaaRecords);
        Assert.Null(fetched.CaaIssuerDomain);
    }

    /// <summary>
    ///     Checks CAA policy and issuer values through create, replace and patch operations.
    /// </summary>
    [Fact]
    public async Task Zone_WithCaaSettingsSetOnCreateAndReplaceAndPatch_RoundTripsEachTime()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();
        string zoneName = $"caa-set-{Guid.NewGuid():N}.example.com";

        // Set both fields explicitly on creation.
        HttpResponseMessage createZoneResponse = await client.PostAsJsonAsync(
            "/api/zones",
            new
            {
                name = zoneName,
                type = "Primary",
                autoManageCaaRecords = true,
                caaIssuerDomain = "letsencrypt.org",
            }
        );
        Assert.Equal(HttpStatusCode.Created, createZoneResponse.StatusCode);
        ZoneDetail zone = await createZoneResponse.Content.ReadFromJsonAsync<ZoneDetail>();
        Assert.True(zone.AutoManageCaaRecords);
        Assert.Equal("letsencrypt.org", zone.CaaIssuerDomain);

        // PUT (full replace) can flip the flag off and change the issuer domain.
        HttpResponseMessage replaceResponse = await client.PutAsJsonAsync(
            $"/api/zones/{zone.Id}",
            new
            {
                name = zoneName,
                type = "Primary",
                autoManageCaaRecords = false,
                caaIssuerDomain = "pki.goog",
            }
        );
        Assert.Equal(HttpStatusCode.NoContent, replaceResponse.StatusCode);

        HttpResponseMessage afterReplaceResponse = await client.GetAsync($"/api/zones/{zone.Id}");
        ZoneDetail afterReplace =
            await afterReplaceResponse.Content.ReadFromJsonAsync<ZoneDetail>();
        Assert.False(afterReplace.AutoManageCaaRecords);
        Assert.Equal("pki.goog", afterReplace.CaaIssuerDomain);

        // PATCH (RFC 7396 JSON Merge Patch) can touch just one of the two fields...
        HttpResponseMessage patchResponse = await client.SendAsync(
            PatchRequest($"/api/zones/{zone.Id}", new { autoManageCaaRecords = true })
        );
        Assert.Equal(HttpStatusCode.NoContent, patchResponse.StatusCode);

        HttpResponseMessage afterPatchResponse = await client.GetAsync($"/api/zones/{zone.Id}");
        ZoneDetail afterPatch = await afterPatchResponse.Content.ReadFromJsonAsync<ZoneDetail>();
        Assert.True(afterPatch.AutoManageCaaRecords);
        // The field the patch did not name must be unchanged.
        Assert.Equal("pki.goog", afterPatch.CaaIssuerDomain);

        // ...and an explicit JSON null clears a field back to "inherit the global default".
        HttpResponseMessage clearPatchResponse = await client.SendAsync(
            PatchRequest(
                $"/api/zones/{zone.Id}",
                new { autoManageCaaRecords = (bool?)null, caaIssuerDomain = (string)null }
            )
        );
        Assert.Equal(HttpStatusCode.NoContent, clearPatchResponse.StatusCode);

        HttpResponseMessage afterClearResponse = await client.GetAsync($"/api/zones/{zone.Id}");
        ZoneDetail afterClear = await afterClearResponse.Content.ReadFromJsonAsync<ZoneDetail>();
        Assert.Null(afterClear.AutoManageCaaRecords);
        Assert.Null(afterClear.CaaIssuerDomain);
    }

    /// <summary>
    ///     Checks inherited validation is off by default and that all three write operations can
    ///     change the setting.
    /// </summary>
    [Fact]
    public async Task Zone_ValidateDnssecSwitch_DefaultsOffAndRoundTripsThroughCreateReplaceAndPatch()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();
        string zoneName = $"validate-{Guid.NewGuid():N}.example.com";

        HttpResponseMessage createResponse = await client.PostAsJsonAsync(
            "/api/zones",
            new
            {
                name = zoneName,
                type = "Forwarder",
                forwarderAddresses = new[] { "192.0.2.53" },
            }
        );
        Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);
        ZoneDetail zone = await createResponse.Content.ReadFromJsonAsync<ZoneDetail>();
        Assert.False(zone.ValidateDnssec);

        Assert.Equal(
            HttpStatusCode.NoContent,
            (
                await client.PutAsJsonAsync(
                    $"/api/zones/{zone.Id}",
                    new
                    {
                        name = zoneName,
                        type = "Forwarder",
                        forwarderAddresses = new[] { "192.0.2.53" },
                        validateDnssec = true,
                    }
                )
            ).StatusCode
        );
        Assert.True(
            (await client.GetFromJsonAsync<ZoneDetail>($"/api/zones/{zone.Id}")).ValidateDnssec
        );

        // A PATCH that does not name the field leaves it alone.
        await client.SendAsync(PatchRequest($"/api/zones/{zone.Id}", new { comments = "x" }));
        Assert.True(
            (await client.GetFromJsonAsync<ZoneDetail>($"/api/zones/{zone.Id}")).ValidateDnssec
        );

        Assert.Equal(
            HttpStatusCode.NoContent,
            (
                await client.SendAsync(
                    PatchRequest($"/api/zones/{zone.Id}", new { validateDnssec = false })
                )
            ).StatusCode
        );
        Assert.False(
            (await client.GetFromJsonAsync<ZoneDetail>($"/api/zones/{zone.Id}")).ValidateDnssec
        );
    }

    /// <summary>
    ///     Returns an explicitly enabled secondary validation setting in the created zone.
    /// </summary>
    [Fact]
    public async Task Zone_ValidateDnssecSwitch_SetOnCreate_IsReturned()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();

        HttpResponseMessage createResponse = await client.PostAsJsonAsync(
            "/api/zones",
            new
            {
                name = $"validate-on-{Guid.NewGuid():N}.example.com",
                type = "Forwarder",
                forwarderAddresses = new[] { "192.0.2.53" },
                validateDnssec = true,
            }
        );

        Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);
        Assert.True((await createResponse.Content.ReadFromJsonAsync<ZoneDetail>()).ValidateDnssec);
    }

    /// <summary>Uses zero NSEC3 iterations when the caller does not specify a value.</summary>
    [Fact]
    public async Task Zone_CreatedWithoutNsec3Iterations_StartsAtZero()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();

        HttpResponseMessage createResponse = await client.PostAsJsonAsync(
            "/api/zones",
            new { name = $"nsec3-default-{Guid.NewGuid():N}.example.com", type = "Primary" }
        );

        Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);
        ZoneDetail zone = await createResponse.Content.ReadFromJsonAsync<ZoneDetail>();
        Assert.Equal(0, zone.Nsec3Iterations);
        Assert.Equal(
            0,
            (await client.GetFromJsonAsync<ZoneDetail>($"/api/zones/{zone.Id}")).Nsec3Iterations
        );
    }

    /// <summary>
    ///     Checks the accepted iteration limit and rejects larger values through each zone write
    ///     path.
    /// </summary>
    [Fact]
    public async Task Zone_WithMoreThan150Nsec3Iterations_IsRefusedOnCreateReplaceAndPatch()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();
        string zoneName = $"nsec3-range-{Guid.NewGuid():N}.example.com";

        // The limit itself is accepted.
        HttpResponseMessage atLimit = await client.PostAsJsonAsync(
            "/api/zones",
            new
            {
                name = zoneName,
                type = "Primary",
                nsec3Iterations = 150,
            }
        );
        Assert.Equal(HttpStatusCode.Created, atLimit.StatusCode);
        ZoneDetail zone = await atLimit.Content.ReadFromJsonAsync<ZoneDetail>();
        Assert.Equal(150, zone.Nsec3Iterations);

        HttpResponseMessage createTooMany = await client.PostAsJsonAsync(
            "/api/zones",
            new
            {
                name = $"nsec3-range-2-{Guid.NewGuid():N}.example.com",
                type = "Primary",
                nsec3Iterations = 151,
            }
        );
        Assert.Equal(HttpStatusCode.BadRequest, createTooMany.StatusCode);
        Assert.Contains("0 and 150", await createTooMany.Content.ReadAsStringAsync());

        HttpResponseMessage replaceTooMany = await client.PutAsJsonAsync(
            $"/api/zones/{zone.Id}",
            new
            {
                name = zoneName,
                type = "Primary",
                nsec3Iterations = 151,
            }
        );
        Assert.Equal(HttpStatusCode.BadRequest, replaceTooMany.StatusCode);

        HttpResponseMessage patchTooMany = await client.SendAsync(
            PatchRequest($"/api/zones/{zone.Id}", new { nsec3Iterations = 151 })
        );
        Assert.Equal(HttpStatusCode.BadRequest, patchTooMany.StatusCode);

        // The refused writes left the stored count alone.
        Assert.Equal(
            150,
            (await client.GetFromJsonAsync<ZoneDetail>($"/api/zones/{zone.Id}")).Nsec3Iterations
        );
    }

    /// <summary>
    ///     Rejects an APL address part with redundant trailing bytes and verifies no record is
    ///     stored.
    /// </summary>
    [Fact]
    public async Task CreateRecord_WithAnAplPartThatEndsInAZeroOctet_ReturnsBadRequestAndStoresNothing()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();
        string zoneName = $"apl-{Guid.NewGuid():N}.example.com";
        HttpResponseMessage createZoneResponse = await client.PostAsJsonAsync(
            "/api/zones",
            new { name = zoneName, type = "Primary" }
        );
        Assert.Equal(HttpStatusCode.Created, createZoneResponse.StatusCode);
        ZoneDetail zone = await createZoneResponse.Content.ReadFromJsonAsync<ZoneDetail>();
        // The zone needs its SOA first, so the 400 below can only come from the APL rule.
        HttpResponseMessage soaResponse = await client.PostAsJsonAsync(
            $"/api/zones/{zone.Id}/records",
            new
            {
                name = zoneName,
                type = "SOA",
                timeToLiveSeconds = 3600,
                data = new
                {
                    primaryNameServer = $"ns1.{zoneName}",
                    responsiblePersonMailbox = $"admin.{zoneName}",
                    serial = 1,
                    refreshSeconds = 3600,
                    retrySeconds = 600,
                    expireSeconds = 604800,
                    minimumTtlSeconds = 300,
                },
            }
        );
        Assert.Equal(HttpStatusCode.Created, soaResponse.StatusCode);

        // 0A 00 00 is 10.0.0.0/24 padded with the trailing zero octets RFC 3123 Section 4 forbids.
        HttpResponseMessage response = await client.PostAsJsonAsync(
            $"/api/zones/{zone.Id}/records",
            new
            {
                name = zoneName,
                type = "APL",
                timeToLiveSeconds = 300,
                data = new
                {
                    items = new[]
                    {
                        new
                        {
                            addressFamily = 1,
                            prefixLength = 24,
                            negated = false,
                            addressFamilyDependentPart = new byte[] { 10, 0, 0 },
                        },
                    },
                },
            }
        );

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        PagedResult<RecordDetail> page = await (
            await client.GetAsync($"/api/zones/{zone.Id}/records")
        ).Content.ReadFromJsonAsync<PagedResult<RecordDetail>>();
        // Only the SOA exists.
        Assert.Equal(1, page.TotalCount);
    }

    /// <summary>
    ///     Refuses a CNAME target with an empty label and preserves the zone's existing records.
    /// </summary>
    [Fact]
    public async Task CreateRecord_WithACnameTargetThatHasAnEmptyLabel_ReturnsBadRequestAndStoresNothing()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();
        string zoneName = $"badname-{Guid.NewGuid():N}.example.com";
        HttpResponseMessage createZoneResponse = await client.PostAsJsonAsync(
            "/api/zones",
            new { name = zoneName, type = "Primary" }
        );
        Assert.Equal(HttpStatusCode.Created, createZoneResponse.StatusCode);
        ZoneDetail zone = await createZoneResponse.Content.ReadFromJsonAsync<ZoneDetail>();
        HttpResponseMessage soaResponse = await client.PostAsJsonAsync(
            $"/api/zones/{zone.Id}/records",
            new
            {
                name = zoneName,
                type = "SOA",
                timeToLiveSeconds = 3600,
                data = new
                {
                    primaryNameServer = $"ns1.{zoneName}",
                    responsiblePersonMailbox = $"admin.{zoneName}",
                    serial = 1,
                    refreshSeconds = 3600,
                    retrySeconds = 600,
                    expireSeconds = 604800,
                    minimumTtlSeconds = 300,
                },
            }
        );
        Assert.Equal(HttpStatusCode.Created, soaResponse.StatusCode);

        HttpResponseMessage response = await client.PostAsJsonAsync(
            $"/api/zones/{zone.Id}/records",
            new
            {
                name = $"alias.{zoneName}",
                type = "CNAME",
                timeToLiveSeconds = 300,
                data = new { target = "a..b." },
            }
        );

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        PagedResult<RecordDetail> page = await (
            await client.GetAsync($"/api/zones/{zone.Id}/records")
        ).Content.ReadFromJsonAsync<PagedResult<RecordDetail>>();
        // Only the SOA exists.
        Assert.Equal(1, page.TotalCount);
    }

    /// <summary>
    ///     This method creates a Primary zone with its SOA record over HTTP.
    /// </summary>
    /// <returns>The new zone's name and identifier.</returns>
    private static async Task<(string Name, Guid Id)> CreateZoneWithSoaAsync(
        HttpClient client,
        string prefix
    )
    {
        string zoneName = $"{prefix}-{Guid.NewGuid():N}.example.com";
        HttpResponseMessage createZoneResponse = await client.PostAsJsonAsync(
            "/api/zones",
            new { name = zoneName, type = "Primary" }
        );
        Assert.Equal(HttpStatusCode.Created, createZoneResponse.StatusCode);
        ZoneDetail zone = await createZoneResponse.Content.ReadFromJsonAsync<ZoneDetail>();
        HttpResponseMessage soaResponse = await client.PostAsJsonAsync(
            $"/api/zones/{zone.Id}/records",
            new
            {
                name = zoneName,
                type = "SOA",
                timeToLiveSeconds = 3600,
                data = new
                {
                    primaryNameServer = $"ns1.{zoneName}",
                    responsiblePersonMailbox = $"admin.{zoneName}",
                    serial = 1,
                    refreshSeconds = 3600,
                    retrySeconds = 600,
                    expireSeconds = 604800,
                    minimumTtlSeconds = 300,
                },
            }
        );
        Assert.Equal(HttpStatusCode.Created, soaResponse.StatusCode);
        return (zoneName, zone.Id);
    }

    /// <summary>
    ///     Record data that does not parse for its type (an address that is not an IP address, a
    ///     TXT record whose text field has the wrong name, a missing required field) is refused
    ///     with 400 that names the field, and nothing is stored.
    /// </summary>
    [Theory]
    [InlineData("A", """{"address":"not-an-ip"}""", "address")]
    [InlineData("A", """{"address":"2001:db8::1"}""", "IPv4")]
    [InlineData("TXT", """{"text":"hello"}""", "values")]
    [InlineData("MX", """{"preference":10}""", "exchange")]
    public async Task CreateRecord_WithDataThatDoesNotParseForItsType_ReturnsBadRequestNamingTheFieldAndStoresNothing(
        string type,
        string dataJson,
        string expectedInMessage
    )
    {
        HttpClient client = await CreateAuthenticatedClientAsync();
        (string zoneName, Guid zoneId) = await CreateZoneWithSoaAsync(client, "baddata");

        HttpResponseMessage response = await client.PostAsJsonAsync(
            $"/api/zones/{zoneId}/records",
            new
            {
                name = $"host.{zoneName}",
                type,
                timeToLiveSeconds = 300,
                data = JsonDocument.Parse(dataJson).RootElement,
            }
        );

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(
            expectedInMessage,
            await response.Content.ReadAsStringAsync(),
            StringComparison.Ordinal
        );
        PagedResult<RecordDetail> page = await (
            await client.GetAsync($"/api/zones/{zoneId}/records")
        ).Content.ReadFromJsonAsync<PagedResult<RecordDetail>>();
        // Only the SOA exists.
        Assert.Equal(1, page.TotalCount);
    }

    /// <summary>
    ///     Replacing or patching a stored record with data that does not parse for its type is
    ///     refused with 400 and leaves the stored data as it was.
    /// </summary>
    [Fact]
    public async Task ReplaceAndPatchRecord_WithDataThatDoesNotParse_ReturnBadRequestAndKeepTheStoredData()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();
        (string zoneName, Guid zoneId) = await CreateZoneWithSoaAsync(client, "baddataedit");
        HttpResponseMessage createResponse = await client.PostAsJsonAsync(
            $"/api/zones/{zoneId}/records",
            new
            {
                name = $"host.{zoneName}",
                type = "A",
                timeToLiveSeconds = 300,
                data = new { address = "203.0.113.5" },
            }
        );
        Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);
        RecordDetail record = await createResponse.Content.ReadFromJsonAsync<RecordDetail>();

        HttpResponseMessage putResponse = await client.PutAsJsonAsync(
            $"/api/zones/{zoneId}/records/{record.Id}",
            new
            {
                name = $"host.{zoneName}",
                type = "A",
                timeToLiveSeconds = 300,
                data = new { address = "not-an-ip" },
            }
        );
        Assert.Equal(HttpStatusCode.BadRequest, putResponse.StatusCode);

        HttpResponseMessage patchResponse = await client.SendAsync(
            PatchRequest(
                $"/api/zones/{zoneId}/records/{record.Id}",
                new { data = new { address = "not-an-ip" } }
            )
        );
        Assert.Equal(HttpStatusCode.BadRequest, patchResponse.StatusCode);

        RecordDetail after = await (
            await client.GetAsync($"/api/zones/{zoneId}/records/{record.Id}")
        ).Content.ReadFromJsonAsync<RecordDetail>();
        Assert.Contains("203.0.113.5", after.Data.GetRawText(), StringComparison.Ordinal);
    }

    /// <summary>
    ///     A zone type that names no member is refused with 400 that names the <c>type</c> field,
    ///     and nothing is stored. It must not be read as the first member (a Primary zone).
    /// </summary>
    [Fact]
    public async Task CreateZone_WithAnUnknownType_ReturnsBadRequestNamingTheFieldAndStoresNothing()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();
        string zoneName = $"bogus-type-{Guid.NewGuid():N}.example.com";

        HttpResponseMessage response = await client.PostAsJsonAsync(
            "/api/zones",
            new { name = zoneName, type = "Bogus" }
        );

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        string body = await response.Content.ReadAsStringAsync();
        Assert.Contains("type", body, StringComparison.OrdinalIgnoreCase);

        using IServiceScope scope = factory.Services.CreateScope();
        Assert.Null(
            await scope
                .ServiceProvider.GetRequiredService<IZoneRepository>()
                .FindByNameAsync(zoneName)
        );
    }

    /// <summary>
    ///     A <c>null</c> zone type (a non-nullable field) is a client error, not a server error.
    /// </summary>
    [Fact]
    public async Task CreateZone_WithANullType_ReturnsBadRequest()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();

        HttpResponseMessage response = await client.PostAsJsonAsync(
            "/api/zones",
            new { name = $"null-type-{Guid.NewGuid():N}.example.com", type = (string)null }
        );

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    /// <summary>
    ///     A valid zone type in lower case is still accepted (guard: member names ignore case).
    /// </summary>
    [Fact]
    public async Task CreateZone_WithALowerCaseType_IsCreated()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();

        HttpResponseMessage response = await client.PostAsJsonAsync(
            "/api/zones",
            new { name = $"lower-type-{Guid.NewGuid():N}.example.com", type = "primary" }
        );

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    /// <summary>Validates zone names before creating an authoritative zone.</summary>
    [Fact]
    public async Task CreateZone_WithAnInvalidName_ReturnsBadRequest()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();

        // A DNS label may be at most 63 octets, so a 64-octet label is invalid whatever
        // characters DnsName.TryParse accepts (the wire format restricts none).
        string invalidName = $"{new string('a', 64)}.example.com";

        HttpResponseMessage response = await client.PostAsJsonAsync(
            "/api/zones",
            new { name = invalidName, type = "Primary" }
        );

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    /// <summary>
    ///     Enforces the signing policy's permitted algorithm choices on create, replace and patch.
    /// </summary>
    [Fact]
    public async Task Zone_WithADnssecAlgorithmProhibitedForSigning_IsRejectedOnCreateReplaceAndPatch()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();
        string zoneName = $"prohibited-{Guid.NewGuid():N}.example.com";

        HttpResponseMessage rejectedCreate = await client.PostAsJsonAsync(
            "/api/zones",
            new
            {
                name = zoneName,
                type = "Primary",
                dnssecAlgorithm = "DSA",
            }
        );
        Assert.Equal(HttpStatusCode.BadRequest, rejectedCreate.StatusCode);

        HttpResponseMessage create = await client.PostAsJsonAsync(
            "/api/zones",
            new
            {
                name = zoneName,
                type = "Primary",
                dnssecAlgorithm = "ECDSAP256SHA256",
            }
        );
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        ZoneDetail zone = await create.Content.ReadFromJsonAsync<ZoneDetail>();

        HttpResponseMessage rejectedReplace = await client.PutAsJsonAsync(
            $"/api/zones/{zone.Id}",
            new
            {
                name = zoneName,
                type = "Primary",
                dnssecAlgorithm = "RSASHA1",
            }
        );
        Assert.Equal(HttpStatusCode.BadRequest, rejectedReplace.StatusCode);

        HttpResponseMessage rejectedPatch = await client.SendAsync(
            PatchRequest($"/api/zones/{zone.Id}", new { dnssecAlgorithm = "DSA" })
        );
        Assert.Equal(HttpStatusCode.BadRequest, rejectedPatch.StatusCode);

        // The refused writes changed nothing.
        ZoneDetail after = await (
            await client.GetAsync($"/api/zones/{zone.Id}")
        ).Content.ReadFromJsonAsync<ZoneDetail>();
        Assert.Equal(DnssecAlgorithmEnum.EcdsaP256Sha256, after.DnssecAlgorithm);
    }

    /// <summary>Requires authentication before exposing zone information.</summary>
    [Fact]
    public async Task ZoneEndpoints_WithoutAToken_ReturnUnauthorized()
    {
        HttpClient client = factory.CreateClient();

        HttpResponseMessage response = await client.GetAsync("/api/zones");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    /// <summary>
    ///     Refuses cluster-only key names in the zone TSIG settings, including a case variant.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Zone_WithAClusterKeyAsItsTsigKey_IsRejectedOnCreateReplaceAndPatch(
        bool unusedInvite
    )
    {
        HttpClient client = await CreateAuthenticatedClientAsync();
        string clusterKeyName = $"cluster-{Guid.NewGuid():N}";
        using (IServiceScope scope = factory.Services.CreateScope())
        {
            await scope
                .ServiceProvider.GetRequiredService<ITsigKeyRepository>()
                .AddAsync(
                    new TsigKeyEntity
                    {
                        Id = Guid.NewGuid(),
                        Name = clusterKeyName,
                        AlgorithmName = "hmac-sha256",
                        SecretEncrypted = "not-used",
                        CreatedAtUtc = DateTimeOffset.UtcNow,
                        ClusterNodeId = unusedInvite ? null : Guid.NewGuid(),
                        ClusterInviteExpiresAtUtc = unusedInvite
                            ? DateTimeOffset.UtcNow.AddHours(1)
                            : null,
                    }
                );
            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        }

        string zoneName = $"cluster-key-{Guid.NewGuid():N}.example.com";
        HttpResponseMessage create = await client.PostAsJsonAsync(
            "/api/zones",
            new
            {
                name = zoneName,
                type = "Secondary",
                tsigKeyName = clusterKeyName,
            }
        );
        Assert.Equal(HttpStatusCode.BadRequest, create.StatusCode);

        // The upper-case spelling names the same key.
        HttpResponseMessage createUpper = await client.PostAsJsonAsync(
            "/api/zones",
            new
            {
                name = zoneName,
                type = "Secondary",
                tsigKeyName = clusterKeyName.ToUpperInvariant(),
            }
        );
        Assert.Equal(HttpStatusCode.BadRequest, createUpper.StatusCode);

        // An ordinary zone can be created, then neither PUT nor PATCH may point it at the key.
        HttpResponseMessage plain = await client.PostAsJsonAsync(
            "/api/zones",
            new { name = zoneName, type = "Primary" }
        );
        plain.EnsureSuccessStatusCode();
        ZoneDetail zone = await plain.Content.ReadFromJsonAsync<ZoneDetail>();

        HttpResponseMessage replace = await client.PutAsJsonAsync(
            $"/api/zones/{zone.Id}",
            new
            {
                name = zoneName,
                type = "Primary",
                tsigKeyName = clusterKeyName,
            }
        );
        Assert.Equal(HttpStatusCode.BadRequest, replace.StatusCode);

        HttpResponseMessage patch = await client.SendAsync(
            PatchRequest($"/api/zones/{zone.Id}", new { tsigKeyName = clusterKeyName })
        );
        Assert.Equal(HttpStatusCode.BadRequest, patch.StatusCode);

        // An operator key, or a name that matches no key yet, is accepted.
        HttpResponseMessage keyResponse = await client.PostAsJsonAsync(
            "/api/tsig-keys",
            new { name = $"zone-key-{Guid.NewGuid():N}" }
        );
        keyResponse.EnsureSuccessStatusCode();
        TsigKeyCreateResponse operatorKey =
            await keyResponse.Content.ReadFromJsonAsync<TsigKeyCreateResponse>();
        HttpResponseMessage patchOk = await client.SendAsync(
            PatchRequest($"/api/zones/{zone.Id}", new { tsigKeyName = operatorKey.Key.Name })
        );
        Assert.Equal(HttpStatusCode.NoContent, patchOk.StatusCode);
        HttpResponseMessage patchUnknown = await client.SendAsync(
            PatchRequest($"/api/zones/{zone.Id}", new { tsigKeyName = "not-created-yet" })
        );
        Assert.Equal(HttpStatusCode.NoContent, patchUnknown.StatusCode);
    }

    /// <summary>
    ///     Persists each TSIG key binding list through zone creation and subsequent edits.
    /// </summary>
    [Fact]
    public async Task Zone_KeyBindingLists_RoundTripThroughCreateReplaceAndPatch()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();
        string zoneName = $"bound-{Guid.NewGuid():N}.example.com";

        HttpResponseMessage create = await client.PostAsJsonAsync(
            "/api/zones",
            new
            {
                name = zoneName,
                type = "Primary",
                updateTsigKeyNames = new[] { "Update-Key.", "update-key", "other-update" },
                transferTsigKeyNames = new[] { "Xfer-Key" },
            }
        );
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        ZoneDetail created = await create.Content.ReadFromJsonAsync<ZoneDetail>();
        Assert.Equal(["update-key", "other-update"], created.UpdateTsigKeyNames);
        Assert.Equal(["xfer-key"], created.TransferTsigKeyNames);

        ZoneDetail fetched = await client.GetFromJsonAsync<ZoneDetail>($"/api/zones/{created.Id}");
        Assert.Equal(created.UpdateTsigKeyNames, fetched.UpdateTsigKeyNames);
        Assert.Equal(created.TransferTsigKeyNames, fetched.TransferTsigKeyNames);

        // A PATCH changes only the field it names.
        HttpResponseMessage patch = await client.SendAsync(
            PatchRequest(
                $"/api/zones/{created.Id}",
                new { transferTsigKeyNames = new[] { "B", "C" } }
            )
        );
        Assert.Equal(HttpStatusCode.NoContent, patch.StatusCode);
        fetched = await client.GetFromJsonAsync<ZoneDetail>($"/api/zones/{created.Id}");
        Assert.Equal(["update-key", "other-update"], fetched.UpdateTsigKeyNames);
        Assert.Equal(["b", "c"], fetched.TransferTsigKeyNames);

        // A PUT without the lists clears them: an empty list accepts no key.
        HttpResponseMessage replace = await client.PutAsJsonAsync(
            $"/api/zones/{created.Id}",
            new { name = zoneName, type = "Primary" }
        );
        Assert.Equal(HttpStatusCode.NoContent, replace.StatusCode);
        fetched = await client.GetFromJsonAsync<ZoneDetail>($"/api/zones/{created.Id}");
        Assert.Empty(fetched.UpdateTsigKeyNames);
        Assert.Empty(fetched.TransferTsigKeyNames);
    }

    /// <summary>
    ///     Persists dynamic update policies and keeps them when an unrelated replace omits those
    ///     fields.
    /// </summary>
    [Fact]
    public async Task Zone_UpdatePolicies_RoundTripAndSurviveAReplaceThatOmitsThem()
    {
        using HttpClient client = await CreateAuthenticatedClientAsync();
        string name = $"policy-{Guid.NewGuid():N}.example.com";
        using HttpResponseMessage create = await client.PostAsJsonAsync(
            "/api/zones",
            new
            {
                name,
                type = "Primary",
                dynamicUpdateEnabled = true,
                gssUpdateEnabled = true,
                gssUpdatePrincipals = new[] { "*@EXAMPLE.COM", "*@EXAMPLE.COM", "*@example.com" },
                gssUpdateProxyPrincipals = new[] { "dhcp@EXAMPLE.COM" },
                unsignedUpdateNetworks = new[]
                {
                    "192.0.2.0/24",
                    "2001:0db8::/32",
                    "2001:db8::/32",
                },
            }
        );
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        JsonElement created = await create.Content.ReadFromJsonAsync<JsonElement>();
        AssertPolicy(created);
        string url = $"/api/zones/{created.GetProperty("id").GetGuid()}";
        AssertPolicy(await client.GetFromJsonAsync<JsonElement>(url));

        // A client that edits other settings through PUT need not send this policy again.
        using HttpResponseMessage replace = await client.PutAsJsonAsync(
            url,
            new
            {
                name,
                type = "Primary",
                dynamicUpdateEnabled = true,
            }
        );
        Assert.Equal(HttpStatusCode.NoContent, replace.StatusCode);
        AssertPolicy(await client.GetFromJsonAsync<JsonElement>(url));

        using HttpResponseMessage patch = await client.SendAsync(
            PatchRequest(
                url,
                new { gssUpdateEnabled = false, gssUpdateProxyPrincipals = Array.Empty<string>() }
            )
        );
        Assert.Equal(HttpStatusCode.NoContent, patch.StatusCode);
        JsonElement patched = await client.GetFromJsonAsync<JsonElement>(url);
        Assert.False(patched.GetProperty("gssUpdateEnabled").GetBoolean());
        Assert.Empty(patched.GetProperty("gssUpdateProxyPrincipals").EnumerateArray());
        Assert.Equal(2, patched.GetProperty("gssUpdatePrincipals").GetArrayLength());
        Assert.Equal(2, patched.GetProperty("unsignedUpdateNetworks").GetArrayLength());

        using HttpResponseMessage clear = await client.PutAsJsonAsync(
            url,
            new
            {
                name,
                type = "Primary",
                dynamicUpdateEnabled = true,
                gssUpdateEnabled = false,
                gssUpdatePrincipals = Array.Empty<string>(),
                unsignedUpdateNetworks = Array.Empty<string>(),
            }
        );
        Assert.Equal(HttpStatusCode.NoContent, clear.StatusCode);
        JsonElement cleared = await client.GetFromJsonAsync<JsonElement>(url);
        Assert.False(cleared.GetProperty("gssUpdateEnabled").GetBoolean());
        Assert.Empty(cleared.GetProperty("gssUpdatePrincipals").EnumerateArray());
        Assert.Empty(cleared.GetProperty("unsignedUpdateNetworks").EnumerateArray());

        static void AssertPolicy(JsonElement zone)
        {
            Assert.True(zone.GetProperty("dynamicUpdateEnabled").GetBoolean());
            Assert.True(zone.TryGetProperty("gssUpdateEnabled", out JsonElement gssUpdateEnabled));
            Assert.True(gssUpdateEnabled.GetBoolean());
            Assert.Equal(
                ["*@EXAMPLE.COM", "*@example.com"],
                zone.GetProperty("gssUpdatePrincipals").Deserialize<string[]>()
            );
            Assert.Equal(
                ["dhcp@EXAMPLE.COM"],
                zone.GetProperty("gssUpdateProxyPrincipals").Deserialize<string[]>()
            );
            Assert.Equal(
                ["192.0.2.0/24", "2001:db8::/32"],
                zone.GetProperty("unsignedUpdateNetworks").Deserialize<string[]>()
            );
            Assert.Empty(zone.GetProperty("updateTsigKeyNames").EnumerateArray());
        }
    }

    /// <summary>Rejects an invalid dynamic-update rule at the write boundary.</summary>
    [Theory]
    [InlineData("gssUpdatePrincipals", "  ")]
    [InlineData("gssUpdateProxyPrincipals", "\t")]
    [InlineData("unsignedUpdateNetworks", "192.0.2.0/33")]
    [InlineData("unsignedUpdateNetworks", "192.0.2.7")]
    public async Task Zone_InvalidUpdatePolicy_ReturnsBadRequest(string field, string entry)
    {
        using HttpClient client = await CreateAuthenticatedClientAsync();
        string name = $"invalid-policy-{Guid.NewGuid():N}.example.com";
        Dictionary<string, object> body = new()
        {
            ["name"] = name,
            ["type"] = "Primary",
            [field] = new[] { entry },
        };
        using HttpResponseMessage badCreate = await client.PostAsJsonAsync("/api/zones", body);
        Assert.Equal(HttpStatusCode.BadRequest, badCreate.StatusCode);

        using HttpResponseMessage create = await client.PostAsJsonAsync(
            "/api/zones",
            new { name, type = "Primary" }
        );
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        JsonElement zone = await create.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(zone.GetProperty("gssUpdateEnabled").GetBoolean());
        Assert.Empty(zone.GetProperty("gssUpdatePrincipals").EnumerateArray());
        Assert.Empty(zone.GetProperty("gssUpdateProxyPrincipals").EnumerateArray());
        Assert.Empty(zone.GetProperty("unsignedUpdateNetworks").EnumerateArray());
        string url = $"/api/zones/{zone.GetProperty("id").GetGuid()}";

        using HttpResponseMessage badReplace = await client.PutAsJsonAsync(url, body);
        Assert.Equal(HttpStatusCode.BadRequest, badReplace.StatusCode);
        using HttpResponseMessage badPatch = await client.SendAsync(
            PatchRequest(url, new Dictionary<string, object> { [field] = new[] { entry } })
        );
        Assert.Equal(HttpStatusCode.BadRequest, badPatch.StatusCode);
    }

    /// <summary>
    ///     Persists aging policy and retains it on a replace that leaves those fields absent.
    /// </summary>
    [Fact]
    public async Task Zone_AgingSettings_RoundTripAndSurviveAReplaceThatOmitsThem()
    {
        using HttpClient client = await CreateAuthenticatedClientAsync();
        string name = $"aging-{Guid.NewGuid():N}.example.com";
        using HttpResponseMessage create = await client.PostAsJsonAsync(
            "/api/zones",
            new
            {
                name,
                type = "Primary",
                agingEnabled = true,
                agingNoRefreshInterval = TimeSpan.FromDays(2),
                agingRefreshInterval = TimeSpan.FromDays(3),
            }
        );
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        JsonElement created = await create.Content.ReadFromJsonAsync<JsonElement>();
        AssertAging(created, enabled: true, noRefreshDays: 2, refreshDays: 3);
        string url = $"/api/zones/{created.GetProperty("id").GetGuid()}";
        AssertAging(
            await client.GetFromJsonAsync<JsonElement>(url),
            enabled: true,
            noRefreshDays: 2,
            refreshDays: 3
        );

        using HttpResponseMessage patch = await client.SendAsync(
            PatchRequest(url, new { agingRefreshInterval = TimeSpan.FromDays(4) })
        );
        Assert.Equal(HttpStatusCode.NoContent, patch.StatusCode);
        using HttpResponseMessage replace = await client.PutAsJsonAsync(
            url,
            new
            {
                name,
                type = "Primary",
                agingEnabled = false,
            }
        );
        Assert.Equal(HttpStatusCode.NoContent, replace.StatusCode);
        AssertAging(
            await client.GetFromJsonAsync<JsonElement>(url),
            enabled: false,
            noRefreshDays: 2,
            refreshDays: 4
        );
    }

    /// <summary>Rejects an invalid aging duration during zone creation or update.</summary>
    [Theory]
    [InlineData("agingNoRefreshInterval", "00:00:00")]
    [InlineData("agingRefreshInterval", "-1.00:00:00")]
    [InlineData("agingRefreshInterval", "10675199.02:48:05.4775807")]
    public async Task Zone_InvalidAgingDuration_ReturnsBadRequest(string field, string duration)
    {
        using HttpClient client = await CreateAuthenticatedClientAsync();
        string name = $"bad-aging-{Guid.NewGuid():N}.example.com";
        Dictionary<string, object> write = new()
        {
            ["name"] = name,
            ["type"] = "Primary",
            [field] = duration,
        };
        using HttpResponseMessage invalidCreate = await client.PostAsJsonAsync("/api/zones", write);
        Assert.Equal(HttpStatusCode.BadRequest, invalidCreate.StatusCode);

        using HttpResponseMessage create = await client.PostAsJsonAsync(
            "/api/zones",
            new { name, type = "Primary" }
        );
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        JsonElement zone = await create.Content.ReadFromJsonAsync<JsonElement>();
        AssertAging(zone, enabled: false, noRefreshDays: 7, refreshDays: 7);
        string url = $"/api/zones/{zone.GetProperty("id").GetGuid()}";

        using HttpResponseMessage invalidReplace = await client.PutAsJsonAsync(url, write);
        Assert.Equal(HttpStatusCode.BadRequest, invalidReplace.StatusCode);
        using HttpResponseMessage invalidPatch = await client.SendAsync(
            PatchRequest(url, new Dictionary<string, string> { [field] = duration })
        );
        Assert.Equal(HttpStatusCode.BadRequest, invalidPatch.StatusCode);
        AssertAging(
            await client.GetFromJsonAsync<JsonElement>(url),
            enabled: false,
            noRefreshDays: 7,
            refreshDays: 7
        );
    }

    /// <summary>
    ///     Confirms scavenging leaves disabled aging unchanged and, once enabled, deletes expired
    ///     dynamic data while preserving static records.
    /// </summary>
    [Fact]
    public async Task Scavenge_ZoneWithExpiredAndStaticRecords_DeletesOnlyTheExpiredRecord()
    {
        using HttpClient client = await CreateAuthenticatedClientAsync();
        (string name, Guid zoneId) = await CreateZoneWithSoaAsync(client, "scavenging");
        string zoneUrl = $"/api/zones/{zoneId}";
        Guid expired = await CreateScavengingRecordAsync(client, zoneUrl, $"expired.{name}");
        Guid keep = await CreateScavengingRecordAsync(client, zoneUrl, $"keep.{name}");
        await SetRefreshForTestAsync(expired, DateTimeOffset.UtcNow.AddDays(-30));

        using HttpResponseMessage disabledPass = await client.PostAsync(
            $"{zoneUrl}/scavenge",
            null
        );
        Assert.Equal(HttpStatusCode.OK, disabledPass.StatusCode);
        Assert.Equal(
            0,
            (await disabledPass.Content.ReadFromJsonAsync<JsonElement>())
                .GetProperty("deletedRecords")
                .GetInt32()
        );

        using HttpResponseMessage enable = await client.SendAsync(
            PatchRequest(zoneUrl, new { agingEnabled = true })
        );
        Assert.Equal(HttpStatusCode.NoContent, enable.StatusCode);

        using HttpResponseMessage pass = await client.PostAsync($"{zoneUrl}/scavenge", null);
        Assert.Equal(HttpStatusCode.OK, pass.StatusCode);
        Assert.Equal(
            1,
            (await pass.Content.ReadFromJsonAsync<JsonElement>())
                .GetProperty("deletedRecords")
                .GetInt32()
        );
        using HttpResponseMessage expiredResponse = await client.GetAsync(
            $"{zoneUrl}/records/{expired}"
        );
        Assert.Equal(HttpStatusCode.NotFound, expiredResponse.StatusCode);
        using HttpResponseMessage keepResponse = await client.GetAsync($"{zoneUrl}/records/{keep}");
        Assert.Equal(HttpStatusCode.OK, keepResponse.StatusCode);

        using HttpResponseMessage unknown = await client.PostAsync(
            $"/api/zones/{Guid.NewGuid()}/scavenge",
            null
        );
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    /// <summary>
    ///     Requires zone write permissions to trigger scavenging even when the account can view the
    ///     zone.
    /// </summary>
    [Fact]
    public async Task Scavenge_CallerOnlyHasZonesRead_ReturnsForbidden()
    {
        using HttpClient administrator = await CreateAuthenticatedClientAsync();
        (_, Guid zoneId) = await CreateZoneWithSoaAsync(administrator, "scavenge-permission");
        string userName = $"scavenger-{Guid.NewGuid():N}";
        const string password = "Scavenge-Test-Password-1234!";
        using HttpResponseMessage createUser = await administrator.PostAsJsonAsync(
            "/api/users",
            new CreateUserRequest(
                userName,
                password,
                $"{userName}@localhost.local",
                "Scavenging test"
            )
        );
        createUser.EnsureSuccessStatusCode();
        UserSummary user = await createUser.Content.ReadFromJsonAsync<UserSummary>();

        using HttpResponseMessage grantRead = await administrator.PostAsJsonAsync(
            $"/api/users/{user.Id}/permissions",
            new UserPermissionRequest("zones:read")
        );
        Assert.Equal(HttpStatusCode.NoContent, grantRead.StatusCode);
        using HttpClient caller = factory.CreateClient();
        using HttpResponseMessage logIn = await caller.PostAsJsonAsync(
            "/api/auth/login",
            new LoginRequest(userName, password)
        );
        logIn.EnsureSuccessStatusCode();
        LoginResponse login = await logIn.Content.ReadFromJsonAsync<LoginResponse>();
        caller.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            login.AccessToken
        );
        using HttpResponseMessage read = await caller.GetAsync($"/api/zones/{zoneId}");
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);

        using HttpResponseMessage denied = await caller.PostAsync(
            $"/api/zones/{zoneId}/scavenge",
            null
        );
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
    }

    /// <summary>
    ///     Clears the dynamic refresh timestamp on an operator edit so the updated record is
    ///     treated as static.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Record_OperatorEdit_ClearsTheDynamicRefreshDate(bool replace)
    {
        using HttpClient client = await CreateAuthenticatedClientAsync();
        (string name, Guid zoneId) = await CreateZoneWithSoaAsync(client, "record-aging");
        string owner = $"record.{name}";
        string zoneUrl = $"/api/zones/{zoneId}";
        Guid id = await CreateScavengingRecordAsync(client, zoneUrl, owner);
        DateTimeOffset refreshedUtc = DateTimeOffset.Parse("2026-11-01T12:00:00Z");
        await SetRefreshForTestAsync(id, refreshedUtc);

        string url = $"{zoneUrl}/records/{id}";
        JsonElement aged = await client.GetFromJsonAsync<JsonElement>(url);
        Assert.True(aged.TryGetProperty("dynamicRefreshedUtc", out JsonElement timestamp));
        Assert.Equal(refreshedUtc, timestamp.GetDateTimeOffset());

        using HttpResponseMessage edit = replace
            ? await client.PutAsJsonAsync(
                url,
                new
                {
                    name = owner,
                    type = "A",
                    timeToLiveSeconds = 300,
                    data = new { address = "192.0.2.21" },
                    dynamicRefreshedUtc = refreshedUtc,
                }
            )
            : await client.SendAsync(
                PatchRequest(
                    url,
                    new
                    {
                        data = new { address = "192.0.2.21" },
                        dynamicRefreshedUtc = refreshedUtc,
                    }
                )
            );
        Assert.Equal(HttpStatusCode.NoContent, edit.StatusCode);
        JsonElement edited = await client.GetFromJsonAsync<JsonElement>(url);
        Assert.Equal(JsonValueKind.Null, edited.GetProperty("dynamicRefreshedUtc").ValueKind);
        Assert.Equal("192.0.2.21", edited.GetProperty("data").GetProperty("address").GetString());
    }

    private static void AssertAging(
        JsonElement zone,
        bool enabled,
        int noRefreshDays,
        int refreshDays
    )
    {
        Assert.True(zone.TryGetProperty("agingEnabled", out JsonElement agingEnabled));
        Assert.Equal(enabled, agingEnabled.GetBoolean());
        Assert.Equal(
            TimeSpan.FromDays(noRefreshDays),
            zone.GetProperty("agingNoRefreshInterval").Deserialize<TimeSpan>()
        );
        Assert.Equal(
            TimeSpan.FromDays(refreshDays),
            zone.GetProperty("agingRefreshInterval").Deserialize<TimeSpan>()
        );
    }

    private static async Task<Guid> CreateScavengingRecordAsync(
        HttpClient client,
        string zoneUrl,
        string owner
    )
    {
        using HttpResponseMessage create = await client.PostAsJsonAsync(
            $"{zoneUrl}/records",
            new
            {
                name = owner,
                type = "A",
                timeToLiveSeconds = 300,
                data = new { address = "192.0.2.10" },
                dynamicRefreshedUtc = DateTimeOffset.UtcNow,
            }
        );
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        JsonElement record = await create.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(record.TryGetProperty("dynamicRefreshedUtc", out JsonElement timestamp));
        Assert.Equal(JsonValueKind.Null, timestamp.ValueKind);
        return record.GetProperty("id").GetGuid();
    }

    private async Task SetRefreshForTestAsync(Guid recordId, DateTimeOffset refreshedUtc)
    {
        // The REST write endpoints cannot seed a dynamic timestamp.
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        IRecordRepository records = scope.ServiceProvider.GetRequiredService<IRecordRepository>();
        RecordEntity record = await records.GetByIdAsync(recordId);
        record.DynamicRefreshedUtc = refreshedUtc;
        records.Update(record);
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
    }

    /// <summary>
    ///     Rejects cluster-only and malformed key names while accepting a syntactically valid
    ///     binding that has no stored key.
    /// </summary>
    [Fact]
    public async Task Zone_KeyBindingLists_RejectAClusterKeyAndAMalformedName()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();
        string clusterKeyName = $"cluster-bind-{Guid.NewGuid():N}";
        using (IServiceScope scope = factory.Services.CreateScope())
        {
            await scope
                .ServiceProvider.GetRequiredService<ITsigKeyRepository>()
                .AddAsync(
                    new TsigKeyEntity
                    {
                        Id = Guid.NewGuid(),
                        Name = clusterKeyName,
                        AlgorithmName = "hmac-sha256",
                        SecretEncrypted = "not-used",
                        CreatedAtUtc = DateTimeOffset.UtcNow,
                        ClusterNodeId = Guid.NewGuid(),
                    }
                );
            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        }

        string zoneName = $"bound-bad-{Guid.NewGuid():N}.example.com";

        foreach (string field in new[] { "updateTsigKeyNames", "transferTsigKeyNames" })
        {
            Dictionary<string, object> clusterBody = new()
            {
                ["name"] = zoneName,
                ["type"] = "Primary",
                [field] = new[] { clusterKeyName.ToUpperInvariant() },
            };
            Assert.Equal(
                HttpStatusCode.BadRequest,
                (await client.PostAsJsonAsync("/api/zones", clusterBody)).StatusCode
            );

            Dictionary<string, object> malformedBody = new()
            {
                ["name"] = zoneName,
                ["type"] = "Primary",
                [field] = new[] { "bad..name" },
            };
            Assert.Equal(
                HttpStatusCode.BadRequest,
                (await client.PostAsJsonAsync("/api/zones", malformedBody)).StatusCode
            );
        }

        HttpResponseMessage plain = await client.PostAsJsonAsync(
            "/api/zones",
            new { name = zoneName, type = "Primary" }
        );
        plain.EnsureSuccessStatusCode();
        ZoneDetail zone = await plain.Content.ReadFromJsonAsync<ZoneDetail>();

        HttpResponseMessage patchCluster = await client.SendAsync(
            PatchRequest(
                $"/api/zones/{zone.Id}",
                new { updateTsigKeyNames = new[] { clusterKeyName } }
            )
        );
        Assert.Equal(HttpStatusCode.BadRequest, patchCluster.StatusCode);

        // A name that matches no key yet is accepted, as for tsigKeyName.
        HttpResponseMessage patchUnknown = await client.SendAsync(
            PatchRequest(
                $"/api/zones/{zone.Id}",
                new { updateTsigKeyNames = new[] { "not-created-yet" } }
            )
        );
        Assert.Equal(HttpStatusCode.NoContent, patchUnknown.StatusCode);
    }
}
