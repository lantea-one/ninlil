using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Ninlil.Web.Models;

// Define our namespace.
namespace Ninlil.Web.Tests;

/// <summary>
///     Verifies that the administration APIs reject forwarder definitions that the configured
///     proxy cannot carry. A second host applies the proxy policy with forwarding disabled, so
///     these write requests never make an upstream connection.
/// </summary>
[Collection(WebTestCollection.Name)]
public sealed class ForwardingProxyAdmissionTests(NinlilDnsWebApplicationFactory factory)
{
    /// <summary>Rejects unsupported upstream transports on global and zone forwarder writes.</summary>
    [Theory]
    [InlineData("/api/forwarders", "socks5", "tcp://192.0.2.53", "udp://192.0.2.53")]
    [InlineData(
        "/api/forwarders",
        "http",
        "https://dns.example.test/dns-query",
        "tls://192.0.2.53"
    )]
    [InlineData("/api/zones", "socks5", "tcp://192.0.2.53", "udp://192.0.2.53")]
    [InlineData("/api/zones", "http", "https://dns.example.test/dns-query", "tls://192.0.2.53")]
    public async Task ForwarderWrites_WithAnIncompatibleProxyTransport_ReturnBadRequest(
        string path,
        string scheme,
        string supported,
        string unsupported
    )
    {
        using WebApplicationFactory<Program> host = CreateProxyHost(scheme);
        using HttpClient client = host.CreateClient();
        using HttpResponseMessage loginResponse = await client.PostAsJsonAsync(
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

        string suffix = $"proxy-{Guid.NewGuid():N}.example.test";
        object Write(string name, string definition) =>
            path == "/api/zones"
                ? new
                {
                    name,
                    type = "Forwarder",
                    forwarderAddresses = new[] { definition },
                }
                : new { name, definitionString = definition };

        using HttpResponseMessage validCreate = await client.PostAsJsonAsync(
            path,
            Write(suffix, supported)
        );
        Assert.Equal(HttpStatusCode.Created, validCreate.StatusCode);
        Uri item = validCreate.Headers.Location;
        try
        {
            using HttpResponseMessage invalidCreate = await client.PostAsJsonAsync(
                path,
                Write($"invalid-{suffix}", unsupported)
            );
            if (invalidCreate.StatusCode == HttpStatusCode.Created)
            {
                using HttpResponseMessage invalidDeleted = await client.DeleteAsync(
                    invalidCreate.Headers.Location
                );
                invalidDeleted.EnsureSuccessStatusCode();
            }

            using HttpResponseMessage replace = await client.PutAsJsonAsync(
                item,
                Write(suffix, unsupported)
            );
            using HttpResponseMessage patch = await client.PatchAsJsonAsync(
                item,
                Write(suffix, unsupported)
            );
            foreach (HttpResponseMessage response in new[] { invalidCreate, replace, patch })
            {
                Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
                Assert.Contains(
                    "proxy",
                    await response.Content.ReadAsStringAsync(),
                    StringComparison.OrdinalIgnoreCase
                );
            }
        }
        finally
        {
            using HttpResponseMessage deleted = await client.DeleteAsync(item);
            deleted.EnsureSuccessStatusCode();
        }
    }

    private WebApplicationFactory<Program> CreateProxyHost(string scheme)
    {
        // The forwarding policy reads these options while services are registered.
        const string proxyVariable = "NINLIL_DNS_SERVER_FORWARDING_PROXY_URL";
        const string enableVariable = "NINLIL_DNS_SERVER_FORWARDING_ENABLE";
        string previousProxy = Environment.GetEnvironmentVariable(proxyVariable);
        string previousEnable = Environment.GetEnvironmentVariable(enableVariable);
        try
        {
            Environment.SetEnvironmentVariable(proxyVariable, $"{scheme}://127.0.0.1:1080");
            Environment.SetEnvironmentVariable(enableVariable, "false");
            return factory.CreateSecondHost(_ => { });
        }
        finally
        {
            Environment.SetEnvironmentVariable(proxyVariable, previousProxy);
            Environment.SetEnvironmentVariable(enableVariable, previousEnable);
        }
    }
}
