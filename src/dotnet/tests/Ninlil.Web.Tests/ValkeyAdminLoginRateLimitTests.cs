using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Ninlil.Common.Valkey;
using Ninlil.Dns.Data.EngineHosts;
using Ninlil.Web.Models;

// Define our namespace.
namespace Ninlil.Web.Tests;

/// <summary>
///     Sends sign-in requests through two independent Ninlil hosts sharing a Valkey instance.
///     Both in-memory HTTP clients enter the same unknown-address partition.
/// </summary>
[Collection(WebTestCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class ValkeyAdminLoginRateLimitTests(NinlilDnsWebApplicationFactory factory)
{
    /// <summary>Three failed sign-ins across two nodes consume the budget even for a valid next password.</summary>
    [Fact]
    public async Task Login_WhenTwoPeersShareValkey_RejectsTheFourthClusterAttempt()
    {
        await using ValkeyHost valkey = new();
        using CancellationTokenSource deadline = new(TimeSpan.FromMinutes(2));
        await valkey.StartAsync(deadline.Token);

        Dictionary<string, string> settings = new()
        {
            ["NINLIL_VALKEY_CONNECTION_STRING"] = valkey.ConnectionString,
            ["NINLIL_VALKEY_KEY_PREFIX"] = $"login-test-{Guid.NewGuid():N}",
            ["NINLIL_VALKEY_ENABLE_CACHE_INVALIDATION"] = "false",
            ["NINLIL_VALKEY_ENABLE_SHARED_RATE_LIMIT"] = "true",
            ["NINLIL_DNS_SERVER_ADMIN_LOGIN_RATE_LIMIT_ENABLE"] = "true",
            ["NINLIL_DNS_SERVER_ADMIN_LOGIN_RATE_LIMIT_PERMIT_LIMIT"] = "3",
            ["NINLIL_DNS_SERVER_ADMIN_LOGIN_RATE_LIMIT_WINDOW"] = "00:05:00",
        };

        // Program selects its services before the test configuration callback. WebTestCollection
        // serializes these process-wide assignments and each host retains its startup settings.
        Dictionary<string, string> previous = settings.Keys.ToDictionary(
            key => key,
            Environment.GetEnvironmentVariable
        );
        try
        {
            foreach ((string name, string value) in settings)
                Environment.SetEnvironmentVariable(name, value);

            // Run all requests in the same epoch-aligned window even if CI starts near its end.
            var clock = new WindowClock();
            using WebApplicationFactory<Program> first = factory.CreateSecondHost(builder =>
                builder.ConfigureTestServices(services =>
                    services.AddSingleton<TimeProvider>(clock)
                )
            );
            using WebApplicationFactory<Program> second = factory.CreateSecondHost(builder =>
                builder.ConfigureTestServices(services =>
                    services.AddSingleton<TimeProvider>(clock)
                )
            );

            foreach (var peer in new[] { first, second })
            {
                IValkeyConnection connection =
                    peer.Services.GetRequiredService<IValkeyConnection>();
                while (!connection.IsConnected)
                    await Task.Delay(25, deadline.Token);
            }

            using HttpClient firstClient = first.CreateClient();
            using HttpClient secondClient = second.CreateClient();
            LoginRequest denied = new(
                NinlilDnsWebApplicationFactory.AdminUserName,
                "incorrect-test-password"
            );
            foreach (HttpClient client in new[] { firstClient, firstClient, secondClient })
            {
                using HttpResponseMessage response = await client.PostAsJsonAsync(
                    "/api/auth/login",
                    denied,
                    deadline.Token
                );
                Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            }

            LoginRequest valid = new(
                NinlilDnsWebApplicationFactory.AdminUserName,
                NinlilDnsWebApplicationFactory.AdminPassword
            );
            using HttpResponseMessage rejected = await secondClient.PostAsJsonAsync(
                "/api/auth/login",
                valid,
                deadline.Token
            );
            Assert.Equal(HttpStatusCode.TooManyRequests, rejected.StatusCode);
            Assert.Equal(TimeSpan.FromMinutes(2), rejected.Headers.RetryAfter?.Delta);
        }
        finally
        {
            foreach ((string name, string value) in previous)
                Environment.SetEnvironmentVariable(name, value);
        }
    }

    /// <summary>Holds UTC two minutes before the end of a shared window on both test hosts.</summary>
    private sealed class WindowClock : TimeProvider
    {
        private readonly DateTimeOffset instant = new(
            DateTime.UtcNow.Date.AddMinutes(3),
            TimeSpan.Zero
        );

        /// <inheritdoc />
        public override DateTimeOffset GetUtcNow() => instant;
    }
}
