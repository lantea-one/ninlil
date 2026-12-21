using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Common.Wire.MasterFile;
using Ninlil.Dns.Common.Wire.Records;
using Ninlil.Web.Models;

// Define our namespace.
namespace Ninlil.Web.Tests;

/// <summary>Exercises master-file import and export over HTTP on the shared web host.</summary>
[Collection(WebTestCollection.Name)]
public sealed class ZoneFileImportTests(NinlilDnsWebApplicationFactory factory)
{
    /// <summary>A dry run calculates the delta without adding records to the zone.</summary>
    [Fact]
    public async Task Import_WithDryRun_ReportsRecordCountsAndWritesNothing()
    {
        using HttpClient client = await AuthenticateAsync();
        string name = $"zone-file-{Guid.NewGuid():N}.example.com";
        using HttpResponseMessage created = await client.PostAsJsonAsync(
            "/api/zones",
            new { name, type = "Primary" }
        );
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        ZoneDetail zone = await created.Content.ReadFromJsonAsync<ZoneDetail>();
        string url = $"/api/zones/{zone.Id}";
        try
        {
            using HttpResponseMessage response = await client.PostAsJsonAsync(
                url + "/import",
                new
                {
                    text = ZoneText(name),
                    mode = "Merge",
                    dryRun = true,
                }
            );
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            JsonElement result = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(3, result.GetProperty("added").GetInt32());
            Assert.Equal(0, result.GetProperty("removed").GetInt32());
            Assert.Equal(0, result.GetProperty("unchanged").GetInt32());
            Assert.True(result.GetProperty("dryRun").GetBoolean());
            Assert.Equal(
                0,
                (await client.GetFromJsonAsync<JsonElement>(url + "/records"))
                    .GetProperty("totalCount")
                    .GetInt32()
            );
        }
        finally
        {
            await client.DeleteAsync(url);
        }
    }

    /// <summary>Merge retains unlisted records and replace removes them through the journaled path.</summary>
    [Theory]
    [InlineData("Merge", 0, true)]
    [InlineData("Replace", 1, false)]
    public async Task Import_WithAnUnlistedRecord_AppliesTheSelectedMode(
        string mode,
        int removed,
        bool retainsOld
    )
    {
        using HttpClient client = await AuthenticateAsync();
        string name = $"zone-file-{Guid.NewGuid():N}.example.com";
        string url = await CreateFromFileAsync(client, ZoneText(name) + "old IN A 192.0.2.9\n");
        try
        {
            using HttpResponseMessage response = await client.PostAsJsonAsync(
                url + "/import",
                new
                {
                    text = ZoneText(name) + "new IN A 192.0.2.10\n",
                    mode,
                    dryRun = false,
                }
            );
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            JsonElement result = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(1, result.GetProperty("added").GetInt32());
            Assert.Equal(removed, result.GetProperty("removed").GetInt32());
            string export = await client.GetStringAsync(url + "/export");
            Assert.Equal(retainsOld, export.Contains("192.0.2.9", StringComparison.Ordinal));
            Assert.Contains("192.0.2.10", export);
            MasterFileReadResult exported = MasterFileReader.Read(export);
            Assert.Empty(exported.Errors);
            DnsResourceRecord soa = Assert.Single(
                exported.Records,
                record => record.Type == DnsResourceRecordTypeEnum.Soa
            );
            Assert.Equal(
                11u,
                Assert
                    .IsType<SoaRecordData>(DnsRecordDataCodecRegistry.Decode(soa.Type, soa.Data))
                    .Serial
            );
        }
        finally
        {
            await client.DeleteAsync(url);
        }
    }

    /// <summary>An explicitly supplied origin can create a zone, with duplicate names rejected.</summary>
    [Fact]
    public async Task CreateFromMasterFile_WithExplicitOrigin_RejectsDuplicate()
    {
        using HttpClient client = await AuthenticateAsync();
        string name = $"zone-file-{Guid.NewGuid():N}.example.com";
        string text = ZoneText(name).Split('\n', 2)[1];
        using HttpResponseMessage response = await client.PostAsJsonAsync(
            "/api/zones/import",
            new
            {
                text,
                origin = name,
                dryRun = true,
            }
        );
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(
            JsonValueKind.Null,
            (await response.Content.ReadFromJsonAsync<JsonElement>())
                .GetProperty("zoneId")
                .ValueKind
        );

        string url = await CreateFromFileAsync(client, text, name);
        try
        {
            using HttpResponseMessage duplicate = await client.PostAsJsonAsync(
                "/api/zones/import",
                new
                {
                    text,
                    origin = name.ToUpperInvariant() + ".",
                    dryRun = false,
                }
            );
            Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        }
        finally
        {
            await client.DeleteAsync(url);
        }
    }

    /// <summary>Self-signing zones omit supplied signing records and report the omission.</summary>
    [Fact]
    public async Task Import_ForASignedZone_SkipsSuppliedDnssecRecords()
    {
        using HttpClient client = await AuthenticateAsync();
        string name = $"zone-file-{Guid.NewGuid():N}.example.com";
        using HttpResponseMessage created = await client.PostAsJsonAsync(
            "/api/zones",
            new
            {
                name,
                type = "Primary",
                isDnssecSigned = true,
            }
        );
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        ZoneDetail zone = await created.Content.ReadFromJsonAsync<ZoneDetail>();
        string url = $"/api/zones/{zone.Id}";
        try
        {
            const string dnskey = "@ IN DNSKEY \\# 5 0100030F01";
            using HttpResponseMessage response = await client.PostAsJsonAsync(
                url + "/import",
                new { text = ZoneText(name) + dnskey, dryRun = false }
            );
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            JsonElement result = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(3, result.GetProperty("added").GetInt32());
            Assert.Contains("DnsKey", result.GetProperty("warnings")[0].GetString());
            Assert.DoesNotContain("DNSKEY", await client.GetStringAsync(url + "/export"));
        }
        finally
        {
            await client.DeleteAsync(url);
        }
    }

    /// <summary>Export is a downloadable master file that imports back to the same zone with no changes.</summary>
    [Fact]
    public async Task Export_ThenPreviewReplace_ReportsAllRecordsUnchanged()
    {
        using HttpClient client = await AuthenticateAsync();
        string name = $"zone-file-{Guid.NewGuid():N}.example.com";
        string url = await CreateFromFileAsync(client, ZoneText(name));
        try
        {
            using HttpResponseMessage exported = await client.GetAsync(url + "/export");
            Assert.Equal(HttpStatusCode.OK, exported.StatusCode);
            Assert.Equal("text/dns", exported.Content.Headers.ContentType.MediaType);
            Assert.Equal("attachment", exported.Content.Headers.ContentDisposition.DispositionType);
            string text = await exported.Content.ReadAsStringAsync();
            using HttpResponseMessage imported = await client.PostAsJsonAsync(
                url + "/import",
                new
                {
                    text,
                    mode = "Replace",
                    dryRun = true,
                }
            );
            Assert.Equal(HttpStatusCode.OK, imported.StatusCode);
            JsonElement result = await imported.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(0, result.GetProperty("added").GetInt32());
            Assert.Equal(0, result.GetProperty("removed").GetInt32());
            Assert.Equal(3, result.GetProperty("unchanged").GetInt32());
        }
        finally
        {
            await client.DeleteAsync(url);
        }
    }

    /// <summary>An unsupported directive produces an error containing the source line.</summary>
    [Fact]
    public async Task CreateFromMasterFile_WithAnInclude_ReturnsLineError()
    {
        using HttpClient client = await AuthenticateAsync();
        string name = $"zone-file-{Guid.NewGuid():N}.example.com";
        using HttpResponseMessage result = await client.PostAsJsonAsync(
            "/api/zones/import",
            new { text = ZoneText(name) + "$INCLUDE missing-file\n", dryRun = false }
        );
        Assert.Equal(HttpStatusCode.BadRequest, result.StatusCode);
        Assert.Contains("Line 6", await result.Content.ReadAsStringAsync());
    }

    /// <summary>An oversized file is rejected before syntax or zone changes are evaluated.</summary>
    [Fact]
    public async Task CreateFromMasterFile_WithOversizedText_ReturnsBadRequest()
    {
        using HttpClient client = await AuthenticateAsync();
        using HttpResponseMessage result = await client.PostAsJsonAsync(
            "/api/zones/import",
            new { text = new string('x', 4 * 1024 * 1024 + 1), dryRun = false }
        );
        Assert.Equal(HttpStatusCode.BadRequest, result.StatusCode);
    }

    /// <summary>Generic input cannot add an unsupported record or silently change lossless data.</summary>
    [Theory]
    [InlineData(@"@ IN TYPE65420 \# 0", "cannot be stored")]
    [InlineData(@"@ IN TXT \# 2 01FF", "without changing it")]
    public async Task CreateFromMasterFile_WithUnstorableData_ReturnsBadRequest(
        string record,
        string reason
    )
    {
        using HttpClient client = await AuthenticateAsync();
        string name = $"zone-file-{Guid.NewGuid():N}.example.com";
        using HttpResponseMessage invalid = await client.PostAsJsonAsync(
            "/api/zones/import",
            new { text = ZoneText(name) + record, dryRun = false }
        );
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        string detail = await invalid.Content.ReadAsStringAsync();
        Assert.Contains(reason, detail);
        Assert.Contains("Line 6", detail);

        // The failed import must not leave an empty zone behind.
        string url = await CreateFromFileAsync(client, ZoneText(name));
        await client.DeleteAsync(url);
    }

    /// <summary>A TTL-only difference does not duplicate an existing record in Merge.</summary>
    [Fact]
    public async Task Import_InMergeModeWithOnlyATtlChange_KeepsTheExistingRecord()
    {
        using HttpClient client = await AuthenticateAsync();
        string name = $"zone-file-{Guid.NewGuid():N}.example.com";
        string url = await CreateFromFileAsync(client, ZoneText(name));
        try
        {
            using HttpResponseMessage response = await client.PostAsJsonAsync(
                url + "/import",
                new
                {
                    text = "ns 600 IN A 192.0.2.1",
                    mode = "Merge",
                    dryRun = false,
                }
            );
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            JsonElement result = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(0, result.GetProperty("added").GetInt32());
            Assert.Equal(3, result.GetProperty("unchanged").GetInt32());
            var file = MasterFileReader.Read(await client.GetStringAsync(url + "/export"));
            DnsResourceRecord address = Assert.Single(
                file.Records,
                row => row.Type == DnsResourceRecordTypeEnum.A
            );
            Assert.Equal(300u, address.TimeToLive);
        }
        finally
        {
            await client.DeleteAsync(url);
        }
    }

    /// <summary>A new member of a record set must use the existing set's TTL.</summary>
    [Fact]
    public async Task Import_IntoRecordSetWithDifferentTtl_RejectsTheNewMember()
    {
        using HttpClient client = await AuthenticateAsync();
        string name = $"zone-file-{Guid.NewGuid():N}.example.com";
        string url = await CreateFromFileAsync(client, ZoneText(name));
        try
        {
            using HttpResponseMessage response = await client.PostAsJsonAsync(
                url + "/import",
                new
                {
                    text = "ns 600 IN A 192.0.2.2",
                    mode = "Merge",
                    dryRun = false,
                }
            );
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Contains("Line 1", await response.Content.ReadAsStringAsync());
            Assert.DoesNotContain("192.0.2.2", await client.GetStringAsync(url + "/export"));
        }
        finally
        {
            await client.DeleteAsync(url);
        }
    }

    /// <summary>Semantic import validation reports the line before creating a zone.</summary>
    [Theory]
    [InlineData("other.example.com. IN A 192.0.2.1", "outside the zone")]
    [InlineData("ns 600 IN A 192.0.2.2", "conflicting TTL")]
    [InlineData("@ IN SOA ns admin 11 3600 600 604800 300", "only one SOA")]
    public async Task CreateFromMasterFile_WithInvalidZoneContent_ReportsTheLine(
        string record,
        string message
    )
    {
        using HttpClient client = await AuthenticateAsync();
        string name = $"zone-file-{Guid.NewGuid():N}.test";
        using HttpResponseMessage response = await client.PostAsJsonAsync(
            "/api/zones/import",
            new { text = ZoneText(name) + record, dryRun = true }
        );
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        string detail = await response.Content.ReadAsStringAsync();
        Assert.Contains("Line 6", detail);
        Assert.Contains(message, detail);
    }

    /// <summary>Names that fit on the wire can still exceed the storage column after escaping.</summary>
    [Fact]
    public async Task CreateFromMasterFile_WithTooLongEscapedOwner_RejectsBeforeWrite()
    {
        using HttpClient client = await AuthenticateAsync();
        string name = $"zone-file-{Guid.NewGuid():N}.test";
        string label = string.Concat(Enumerable.Repeat(@"\001", 63));
        using HttpResponseMessage response = await client.PostAsJsonAsync(
            "/api/zones/import",
            new { text = ZoneText(name) + $"{label} IN A 192.0.2.7", dryRun = true }
        );
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        string detail = await response.Content.ReadAsStringAsync();
        Assert.Contains("Line 6", detail);
        Assert.Contains("storage limit", detail);
    }

    private static async Task<string> CreateFromFileAsync(
        HttpClient client,
        string text,
        string origin = null
    )
    {
        using HttpResponseMessage response = await client.PostAsJsonAsync(
            "/api/zones/import",
            new
            {
                text,
                origin,
                dryRun = false,
            }
        );
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        JsonElement result = await response.Content.ReadFromJsonAsync<JsonElement>();
        return $"/api/zones/{result.GetProperty("zoneId").GetGuid()}";
    }

    private static string ZoneText(string name) =>
        $"$ORIGIN {name}.\n$TTL 300\n@ IN SOA ns admin 10 3600 600 604800 300\n@ IN NS ns\nns IN A 192.0.2.1\n";

    private async Task<HttpClient> AuthenticateAsync()
    {
        HttpClient client = factory.CreateClient();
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
}
