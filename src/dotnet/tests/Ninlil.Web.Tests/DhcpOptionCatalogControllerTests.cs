using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Ninlil.Dhcp.Common.OptionCatalog;
using Ninlil.Web.Controllers;
using Ninlil.Web.Models;

// Define our namespace.
namespace Ninlil.Web.Tests;

/// <summary>
///     This class covers <c>GET /api/dhcp-option-catalog</c> of
///     <see cref="DhcpOptionCatalogController" /> over HTTP on the shared in-process host, signed
///     in as the bootstrap administrator. It checks that the endpoint returns the compiled-in
///     <see cref="Dhcpv4OptionCatalog" /> or <see cref="Dhcpv6OptionCatalog" /> for the requested
///     protocol version, mapped entry by entry, and rejects a missing or unknown protocol version.
/// </summary>
[Collection(WebTestCollection.Name)]
public class DhcpOptionCatalogControllerTests(NinlilDnsWebApplicationFactory factory)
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

    /// <summary>
    ///     Checks that filtering the HTTP option catalog for IPv4 exposes the expected DHCPv4
    ///     entries.
    /// </summary>
    [Fact]
    public async Task List_WithProtocolVersionIPv4_ReturnsTheRealDhcpv4Catalog()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();

        HttpResponseMessage response = await client.GetAsync(
            "/api/dhcp-option-catalog?protocolVersion=IPv4"
        );

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        List<DhcpOptionCatalogEntryDetail> entries = await response.Content.ReadFromJsonAsync<
            List<DhcpOptionCatalogEntryDetail>
        >();

        Assert.Equal(Dhcpv4OptionCatalog.Entries.Count, entries.Count);
        Assert.Contains(entries, entry => entry.Code == 1 && entry.Name == "Subnet Mask");
        Assert.Contains(
            entries,
            entry => entry.Code == 6 && entry.ValueType == DhcpOptionValueTypeEnum.IPv4AddressList
        );

        // Every code is unique and every entry has a name and a description, so the mapping is
        // checked and not just the count.
        Assert.Equal(entries.Select(entry => entry.Code).Distinct().Count(), entries.Count);
        Assert.All(
            entries,
            entry =>
            {
                Assert.False(string.IsNullOrWhiteSpace(entry.Name));
                Assert.False(string.IsNullOrWhiteSpace(entry.Description));
            }
        );
    }

    /// <summary>
    ///     Checks that filtering the catalog for IPv6 exposes the expected DHCPv6 entries.
    /// </summary>
    [Fact]
    public async Task List_WithProtocolVersionIPv6_ReturnsTheRealDhcpv6Catalog()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();

        HttpResponseMessage response = await client.GetAsync(
            "/api/dhcp-option-catalog?protocolVersion=IPv6"
        );

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        List<DhcpOptionCatalogEntryDetail> entries = await response.Content.ReadFromJsonAsync<
            List<DhcpOptionCatalogEntryDetail>
        >();

        Assert.Equal(Dhcpv6OptionCatalog.Entries.Count, entries.Count);
        Assert.Contains(
            entries,
            entry => entry.Code == 23 && entry.Name == "DNS Recursive Name Server"
        );

        // The two catalogs differ in size, so a matching count above shows the IPv6 catalog was
        // returned and not the IPv4 one.
        Assert.NotEqual(Dhcpv4OptionCatalog.Entries.Count, entries.Count);
    }

    /// <summary>
    ///     Checks that address insertion is advertised only for string and address-shaped options.
    /// </summary>
    [Fact]
    public async Task List_ServerAddressEligibleEntries_AreAlwaysAddressOrStringTyped()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();

        foreach (string protocolVersion in new[] { "IPv4", "IPv6" })
        {
            HttpResponseMessage response = await client.GetAsync(
                $"/api/dhcp-option-catalog?protocolVersion={protocolVersion}"
            );
            response.EnsureSuccessStatusCode();

            List<DhcpOptionCatalogEntryDetail> entries = await response.Content.ReadFromJsonAsync<
                List<DhcpOptionCatalogEntryDetail>
            >();

            DhcpOptionValueTypeEnum[] addressTypes =
            [
                DhcpOptionValueTypeEnum.IPv4Address,
                DhcpOptionValueTypeEnum.IPv4AddressList,
                DhcpOptionValueTypeEnum.IPv6Address,
                DhcpOptionValueTypeEnum.IPv6AddressList,
                // TFTP Server Name (66) is text and gets the address as dotted-quad text.
                DhcpOptionValueTypeEnum.String,
            ];

            Assert.All(
                entries.Where(entry => entry.IsServerAddressEligible),
                entry => Assert.Contains(entry.ValueType, addressTypes)
            );
        }
    }

    /// <summary>
    ///     Requires credentials for the DHCP option catalog.
    /// </summary>
    [Fact]
    public async Task List_WithoutAToken_ReturnsUnauthorized()
    {
        HttpClient client = factory.CreateClient();

        HttpResponseMessage response = await client.GetAsync(
            "/api/dhcp-option-catalog?protocolVersion=IPv4"
        );

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    /// <summary>
    ///     Rejects catalog requests that omit the protocol selector.
    /// </summary>
    [Fact]
    public async Task List_WithoutAProtocolVersion_ReturnsBadRequest()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();

        HttpResponseMessage response = await client.GetAsync("/api/dhcp-option-catalog");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    /// <summary>
    ///     Rejects a protocol selector outside the supported DHCP versions.
    /// </summary>
    [Fact]
    public async Task List_WithAnUnrecognizedProtocolVersion_ReturnsBadRequest()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();

        HttpResponseMessage response = await client.GetAsync(
            "/api/dhcp-option-catalog?protocolVersion=this-is-not-a-real-protocol"
        );

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    /// <summary>
    ///     Checks that both protocol catalogs expose the typed metadata needed for structured
    ///     editor fields.
    /// </summary>
    [Fact]
    public async Task List_ForBothProtocols_ShowsTheStructuredValueTypes()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();

        List<DhcpOptionCatalogEntryDetail> v4 = await client.GetFromJsonAsync<
            List<DhcpOptionCatalogEntryDetail>
        >("/api/dhcp-option-catalog?protocolVersion=IPv4");
        List<DhcpOptionCatalogEntryDetail> v6 = await client.GetFromJsonAsync<
            List<DhcpOptionCatalogEntryDetail>
        >("/api/dhcp-option-catalog?protocolVersion=IPv6");

        Assert.Equal(
            DhcpOptionValueTypeEnum.String,
            Assert.Single(v4, entry => entry.Code == 66).ValueType
        );
        Assert.Equal(
            DhcpOptionValueTypeEnum.IPv4AddressList,
            Assert.Single(v4, entry => entry.Code == 150).ValueType
        );
        Assert.Equal(
            DhcpOptionValueTypeEnum.DomainNameList,
            Assert.Single(v6, entry => entry.Code == 24).ValueType
        );
    }
}
