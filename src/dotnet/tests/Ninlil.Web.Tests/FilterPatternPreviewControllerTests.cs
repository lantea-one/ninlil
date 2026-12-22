using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Ninlil.Dns.Common.Enum;
using Ninlil.Web.Controllers;
using Ninlil.Web.Models;

// Define our namespace.
namespace Ninlil.Web.Tests;

/// <summary>
///     This class covers <see cref="FilterPatternPreviewController" /> over HTTP on the shared
///     in-process host, signed in as the bootstrap administrator. It checks the match results for
///     wildcard, regex and domain patterns against the default sample domains and against
///     caller-supplied ones, and that a malformed regex is reported as invalid. The preview
///     compiles patterns with <c>DnsFilterEngine.CompileOrNull</c> and
///     <c>DnsFilterEngine.BuildWildcardRegexPattern</c>, as the filter engine and the write-time
///     validation of <see cref="FilterListEntriesController" /> do.
/// </summary>
[Collection(WebTestCollection.Name)]
public class FilterPatternPreviewControllerTests(NinlilDnsWebApplicationFactory factory)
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
    ///     Checks that wildcard matching returns the expected results across the built-in domain
    ///     samples.
    /// </summary>
    [Fact]
    public async Task Preview_WithAWildcardPattern_MatchesOnlyTheExpectedDefaultSampleDomains()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();

        HttpResponseMessage response = await client.PostAsJsonAsync(
            "/api/filter-pattern-preview",
            new FilterPatternPreviewRequest(DnsFilterEntryKindEnum.Wildcard, "*.example.com")
        );
        response.EnsureSuccessStatusCode();

        FilterPatternPreviewResult result =
            await response.Content.ReadFromJsonAsync<FilterPatternPreviewResult>();
        Assert.True(result.IsValid);
        Assert.Null(result.Error);

        // "*.example.com" matches every subdomain but not the apex, because the glob requires
        // the "." before "example.com".
        Assert.False(Match(result, "example.com"));
        Assert.True(Match(result, "www.example.com"));
        Assert.True(Match(result, "shop.example.com"));
        Assert.False(Match(result, "youtube.com"));
    }

    /// <summary>
    ///     Checks that the regex preview follows the production .NET matcher on matching and
    ///     nonmatching names.
    /// </summary>
    [Fact]
    public async Task Preview_WithARegexPattern_MatchesExactlyWhatDotNetRegexWould()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();

        HttpResponseMessage response = await client.PostAsJsonAsync(
            "/api/filter-pattern-preview",
            new FilterPatternPreviewRequest(DnsFilterEntryKindEnum.Regex, "^ads?\\..+\\.com$")
        );
        response.EnsureSuccessStatusCode();

        FilterPatternPreviewResult result =
            await response.Content.ReadFromJsonAsync<FilterPatternPreviewResult>();
        Assert.True(result.IsValid);
        Assert.True(Match(result, "ads.example.com"));
        Assert.False(Match(result, "www.example.com"));
    }

    /// <summary>
    ///     Checks that domain rules match the domain and descendants without matching another
    ///     suffix.
    /// </summary>
    [Fact]
    public async Task Preview_WithADomainKindPattern_MatchesTheDomainAndItsSubdomainsOnly()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();

        HttpResponseMessage response = await client.PostAsJsonAsync(
            "/api/filter-pattern-preview",
            new FilterPatternPreviewRequest(DnsFilterEntryKindEnum.Domain, "example.com")
        );
        response.EnsureSuccessStatusCode();

        FilterPatternPreviewResult result =
            await response.Content.ReadFromJsonAsync<FilterPatternPreviewResult>();
        Assert.True(result.IsValid);
        Assert.True(Match(result, "example.com"));
        Assert.True(Match(result, "www.example.com"));
        // "unrelated-domain.org" is an unrelated default sample domain. A look-alike such as
        // "notexample.com" is not in DefaultSampleDomains (Match() would throw), so a substring
        // match is not ruled out here.
        Assert.False(Match(result, "unrelated-domain.org"));
    }

    /// <summary>
    ///     Checks that a malformed regex returns an invalid preview with a diagnostic and no
    ///     matches.
    /// </summary>
    [Fact]
    public async Task Preview_WithAMalformedRegex_ReturnsInvalidWithNoMatches()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();

        HttpResponseMessage response = await client.PostAsJsonAsync(
            "/api/filter-pattern-preview",
            new FilterPatternPreviewRequest(DnsFilterEntryKindEnum.Regex, "(unterminated")
        );
        response.EnsureSuccessStatusCode();

        FilterPatternPreviewResult result =
            await response.Content.ReadFromJsonAsync<FilterPatternPreviewResult>();
        Assert.False(result.IsValid);
        Assert.NotNull(result.Error);
        Assert.Empty(result.Matches);
    }

    /// <summary>
    ///     Checks that requesting explicit samples limits matching to those submitted names.
    /// </summary>
    [Fact]
    public async Task Preview_WithCallerSuppliedSampleDomains_TestsOnlyThoseDomains()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();

        HttpResponseMessage response = await client.PostAsJsonAsync(
            "/api/filter-pattern-preview",
            new FilterPatternPreviewRequest(
                DnsFilterEntryKindEnum.Domain,
                "custom.test",
                ["custom.test", "other.test"]
            )
        );
        response.EnsureSuccessStatusCode();

        FilterPatternPreviewResult result =
            await response.Content.ReadFromJsonAsync<FilterPatternPreviewResult>();
        Assert.Equal(2, result.Matches.Count);
        Assert.True(Match(result, "custom.test"));
        Assert.False(Match(result, "other.test"));
    }

    /// <summary>
    ///     Rejects a sample list larger than the twenty-domain preview limit.
    /// </summary>
    [Fact]
    public async Task Preview_WithTwentyOneSampleDomains_ReturnsBadRequest()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();

        HttpResponseMessage response = await PostSamplesAsync(client, NumberedDomains(21));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    /// <summary>
    ///     Checks that the maximum twenty samples all receive match results.
    /// </summary>
    [Fact]
    public async Task Preview_WithTwentySampleDomains_ReturnsAllTwentyMatches()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();

        HttpResponseMessage response = await PostSamplesAsync(client, NumberedDomains(20));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        FilterPatternPreviewResult result =
            await response.Content.ReadFromJsonAsync<FilterPatternPreviewResult>();
        Assert.Equal(20, result.Matches.Count);
    }

    /// <summary>
    ///     Checks that a null sample receives a client validation error instead of a server error.
    /// </summary>
    [Fact]
    public async Task Preview_WithANullSampleDomain_ReturnsBadRequestNotServerError()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();

        HttpResponseMessage response = await PostSamplesAsync(client, ["example.com", null]);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    /// <summary>
    ///     Rejects blank sample names.
    /// </summary>
    [Fact]
    public async Task Preview_WithABlankSampleDomain_ReturnsBadRequest()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();

        HttpResponseMessage response = await PostSamplesAsync(client, ["example.com", "  "]);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    /// <summary>
    ///     Rejects a sample name one character past the supported DNS name limit.
    /// </summary>
    [Fact]
    public async Task Preview_WithA254CharacterSampleDomain_ReturnsBadRequest()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();

        HttpResponseMessage response = await PostSamplesAsync(client, [new string('a', 254)]);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    /// <summary>
    ///     Checks that a sample at the accepted name length limit can be previewed.
    /// </summary>
    [Fact]
    public async Task Preview_WithA253CharacterSampleDomain_ReturnsOk()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();

        HttpResponseMessage response = await PostSamplesAsync(client, [new string('a', 253)]);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    /// <summary>
    ///     Checks that an explicitly empty list uses the built-in sample names.
    /// </summary>
    [Fact]
    public async Task Preview_WithAnEmptySampleList_UsesTheDefaultSet()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();

        HttpResponseMessage response = await PostSamplesAsync(client, []);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        FilterPatternPreviewResult result =
            await response.Content.ReadFromJsonAsync<FilterPatternPreviewResult>();
        Assert.Equal(
            FilterPatternPreviewController.DefaultSampleDomains.Count,
            result.Matches.Count
        );
    }

    /// <summary>
    ///     Requires authentication to preview a filter pattern.
    /// </summary>
    [Fact]
    public async Task FilterPatternPreviewEndpoint_WithoutAToken_ReturnsUnauthorized()
    {
        HttpClient client = factory.CreateClient();

        HttpResponseMessage response = await client.PostAsJsonAsync(
            "/api/filter-pattern-preview",
            new FilterPatternPreviewRequest(DnsFilterEntryKindEnum.Domain, "example.com")
        );

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    /// <summary>
    ///     This method posts a domain-kind preview of "example.com" against the given sample list.
    /// </summary>
    private static Task<HttpResponseMessage> PostSamplesAsync(
        HttpClient client,
        IReadOnlyList<string> samples
    ) =>
        client.PostAsJsonAsync(
            "/api/filter-pattern-preview",
            new FilterPatternPreviewRequest(DnsFilterEntryKindEnum.Domain, "example.com", samples)
        );

    /// <summary>
    ///     This method builds <paramref name="count" /> distinct short sample domains.
    /// </summary>
    private static List<string> NumberedDomains(int count) =>
        [.. Enumerable.Range(1, count).Select(index => $"host{index}.example.com")];

    private static bool Match(FilterPatternPreviewResult result, string domain) =>
        result.Matches.Single(match => match.Domain == domain).IsMatch;
}
