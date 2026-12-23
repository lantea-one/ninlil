using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Identity.Options;
using Ninlil.Dns.Server.Notifications;
using Ninlil.Web.Models;

// Define our namespace.
namespace Ninlil.Web.Tests;

/// <summary>
///     Tests the notification channel API through the in-process HTTP host. Disabled channels
///     isolate delivery history from events produced by other tests in the shared host.
/// </summary>
[Collection(WebTestCollection.Name)]
public class NotificationChannelCrudTests(NinlilDnsWebApplicationFactory factory)
{
    private const string ChannelsPath = "/api/notification-channels";

    private Task<HttpClient> CreateAuthenticatedClientAsync() =>
        AuthenticateAsync(
            factory.CreateClient(),
            NinlilDnsWebApplicationFactory.AdminUserName,
            NinlilDnsWebApplicationFactory.AdminPassword
        );

    private static async Task<HttpClient> AuthenticateAsync(
        HttpClient client,
        string userName,
        string password
    )
    {
        using HttpResponseMessage loginResponse = await client.PostAsJsonAsync(
            "/api/auth/login",
            new LoginRequest(userName, password)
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

    /// <summary>The API rejects email configurations that promise more than one retry.</summary>
    [Fact]
    public async Task Create_EmailChannelWithThreeAttempts_Returns400()
    {
        using HttpClient client = await CreateAuthenticatedClientAsync();
        using HttpResponseMessage response = await client.PostAsJsonAsync(
            "/api/notification-channels",
            new
            {
                name = $"mail-{Guid.NewGuid():N}",
                kind = "Email",
                eventTypeNames = new[] { "DnsZoneChanged" },
                emailRecipients = new[] { "owner@example.test" },
                emailSubjectTemplate = "Zone changed",
                emailBodyTemplate = "Zone {{event.zoneName}} changed",
                maxDeliveryAttempts = 3,
                isDisabled = true,
            }
        );
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    /// <summary>
    ///     Exercises the webhook channel lifecycle and checks stored metadata and the REST response
    ///     at each write.
    /// </summary>
    [Fact]
    public async Task WebhookLifecycle_CreateListGetReplacePatchAndDelete_WorksEndToEnd()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();
        string name = $"webhook-{Guid.NewGuid():N}";
        const string template = """{"message":"Zone {{event.zoneName}} changed"}""";

        // Creating a Bearer-authenticated, HMAC-signed subscription returns both secrets in this
        // response only.
        HttpResponseMessage createResponse = await client.PostAsJsonAsync(
            "/api/notification-channels",
            new
            {
                name,
                kind = "Webhook",
                targetUrl = "https://example.invalid/hook",
                eventTypeNames = new[] { "DnsZoneChanged", "DnsCacheEvicted" },
                authMode = "Bearer",
                authCredentials = new Dictionary<string, string> { ["BearerToken"] = "s3cr3t" },
                enableHmacSigning = true,
                maxDeliveryAttempts = 3,
                isDisabled = true,
                payloadTemplate = template,
                payloadContentType = "application/json",
                comments = "created by test",
            }
        );
        Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);
        NotificationChannelCreateResponse created =
            await createResponse.Content.ReadFromJsonAsync<NotificationChannelCreateResponse>();
        Assert.Equal(name, created.Channel.Name);
        Assert.Equal(NotificationChannelKindEnum.Webhook, created.Channel.Kind);
        Assert.Equal(template, created.Channel.PayloadTemplate);
        Assert.Equal("application/json", created.Channel.PayloadContentType);
        Assert.Empty(created.Channel.EmailRecipients ?? []);
        Assert.Equal("https://example.invalid/hook", created.Channel.TargetUrl);
        Assert.Equal(["DnsZoneChanged", "DnsCacheEvicted"], created.Channel.EventTypeNames);
        Assert.Equal(WebhookAuthModeEnum.Bearer, created.Channel.AuthMode);
        Assert.True(created.Channel.HasHmacSigningSecret);
        Assert.Equal(3, created.Channel.MaxDeliveryAttempts);
        Assert.True(created.Channel.IsDisabled);
        Assert.Equal("s3cr3t", created.AuthCredentials["BearerToken"]);
        Assert.False(string.IsNullOrWhiteSpace(created.HmacSigningSecret));

        // Duplicate name must be rejected.
        HttpResponseMessage duplicateResponse = await client.PostAsJsonAsync(
            "/api/notification-channels",
            new
            {
                name,
                kind = "Webhook",
                targetUrl = "https://example.invalid/other",
                eventTypeNames = new[] { "DnsZoneChanged" },
                isDisabled = true,
            }
        );
        Assert.Equal(HttpStatusCode.Conflict, duplicateResponse.StatusCode);

        // The list shows it, with pagination fields, and neither secret.
        (PagedResult<NotificationChannelDetail> page, string listBody) =
            await FindPageContainingAsync(client, "?kind=Webhook", created.Channel.Id);
        Assert.DoesNotContain("s3cr3t", listBody);
        Assert.DoesNotContain(created.HmacSigningSecret, listBody);
        Assert.Contains(page.Items, item => item.Id == created.Channel.Id);

        // GET by identifier returns neither secret.
        HttpResponseMessage getResponse = await client.GetAsync(
            $"/api/notification-channels/{created.Channel.Id}"
        );
        getResponse.EnsureSuccessStatusCode();
        string getBody = await getResponse.Content.ReadAsStringAsync();
        Assert.DoesNotContain("s3cr3t", getBody);
        Assert.DoesNotContain(created.HmacSigningSecret, getBody);
        NotificationChannelDetail fetched =
            await getResponse.Content.ReadFromJsonAsync<NotificationChannelDetail>();
        Assert.Equal(created.Channel.Id, fetched.Id);
        Assert.True(fetched.HasHmacSigningSecret);

        // PUT replaces metadata and the authentication credentials. The operator supplies those,
        // so returning them is not an issue (see NotificationChannelWriteRequest).
        HttpResponseMessage replaceResponse = await client.PutAsJsonAsync(
            $"/api/notification-channels/{created.Channel.Id}",
            new
            {
                name,
                kind = "Webhook",
                targetUrl = "https://example.invalid/replaced",
                eventTypeNames = new[] { "DnssecZoneResigningCompleted" },
                authMode = "Basic",
                authCredentials = new Dictionary<string, string>
                {
                    ["Username"] = "operator",
                    ["Password"] = "hunter2",
                },
                maxDeliveryAttempts = 5,
                isDisabled = true,
            }
        );
        Assert.Equal(HttpStatusCode.NoContent, replaceResponse.StatusCode);

        HttpResponseMessage afterReplaceResponse = await client.GetAsync(
            $"/api/notification-channels/{created.Channel.Id}"
        );
        NotificationChannelDetail replaced =
            await afterReplaceResponse.Content.ReadFromJsonAsync<NotificationChannelDetail>();
        Assert.Equal(created.Channel.Id, replaced.Id);
        Assert.Equal("https://example.invalid/replaced", replaced.TargetUrl);
        Assert.Equal(["DnssecZoneResigningCompleted"], replaced.EventTypeNames);
        Assert.Equal(WebhookAuthModeEnum.Basic, replaced.AuthMode);
        Assert.Equal(5, replaced.MaxDeliveryAttempts);
        Assert.True(replaced.IsDisabled);
        // The HMAC signing secret set at creation survives the PUT, which cannot change it (see
        // NotificationChannelWriteRequest).
        Assert.True(replaced.HasHmacSigningSecret);

        // PATCH changes only the comments.
        HttpResponseMessage patchResponse = await client.SendAsync(
            PatchRequest(
                $"/api/notification-channels/{created.Channel.Id}",
                new { comments = "patched" }
            )
        );
        Assert.Equal(HttpStatusCode.NoContent, patchResponse.StatusCode);

        HttpResponseMessage afterPatchResponse = await client.GetAsync(
            $"/api/notification-channels/{created.Channel.Id}"
        );
        NotificationChannelDetail patched =
            await afterPatchResponse.Content.ReadFromJsonAsync<NotificationChannelDetail>();
        Assert.Equal("patched", patched.Comments);
        Assert.Equal("https://example.invalid/replaced", patched.TargetUrl);
        Assert.True(patched.IsDisabled);

        // Delete it.
        HttpResponseMessage deleteResponse = await client.DeleteAsync(
            $"/api/notification-channels/{created.Channel.Id}"
        );
        Assert.Equal(HttpStatusCode.NoContent, deleteResponse.StatusCode);

        HttpResponseMessage afterDeleteResponse = await client.GetAsync(
            $"/api/notification-channels/{created.Channel.Id}"
        );
        Assert.Equal(HttpStatusCode.NotFound, afterDeleteResponse.StatusCode);
    }

    /// <summary>
    ///     Keeps both secret fields absent when neither webhook authentication nor signing is
    ///     enabled.
    /// </summary>
    [Fact]
    public async Task Create_WithNoAuthAndNoHmacSigning_NeverRevealsEitherSecretField()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();

        HttpResponseMessage response = await client.PostAsJsonAsync(
            "/api/notification-channels",
            new
            {
                name = $"plain-{Guid.NewGuid():N}",
                kind = "Webhook",
                targetUrl = "https://example.invalid/hook",
                eventTypeNames = new[] { "DnsZoneChanged" },
                isDisabled = true,
            }
        );

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        NotificationChannelCreateResponse created =
            await response.Content.ReadFromJsonAsync<NotificationChannelCreateResponse>();
        Assert.Equal(WebhookAuthModeEnum.None, created.Channel.AuthMode);
        Assert.False(created.Channel.HasHmacSigningSecret);
        Assert.Null(created.AuthCredentials);
        Assert.Null(created.HmacSigningSecret);
        await client.DeleteAsync($"/api/notification-channels/{created.Channel.Id}");
    }

    /// <summary>
    ///     Refuses channel creation when an event name is outside the event catalog.
    /// </summary>
    [Fact]
    public async Task Create_WithAnUnknownEventTypeName_ReturnsBadRequest()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();

        HttpResponseMessage response = await client.PostAsJsonAsync(
            "/api/notification-channels",
            new
            {
                name = $"badevent-{Guid.NewGuid():N}",
                kind = "Webhook",
                targetUrl = "https://example.invalid/hook",
                eventTypeNames = new[] { "NotARealEventType" },
            }
        );

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    /// <summary>
    ///     Names the registry knows but no subscriber delivers: per-query events and the user
    ///     and role events (which never reach a webhook).
    /// </summary>
    public static TheoryData<string> UndeliverableEventTypeNames =>
        ["DnsQueryAnswered", "DnsQueryReceived", "UserAccountChanged"];

    /// <summary>
    ///     Lists deliverable event names when the caller selects a registered event unavailable for
    ///     delivery.
    /// </summary>
    [Theory]
    [MemberData(nameof(UndeliverableEventTypeNames))]
    public async Task Create_WithARegisteredButUndeliverableEventTypeName_ReturnsBadRequestListingTheAcceptedNames(
        string eventTypeName
    )
    {
        HttpClient client = await CreateAuthenticatedClientAsync();

        HttpResponseMessage response = await client.PostAsJsonAsync(
            "/api/notification-channels",
            new
            {
                name = $"undeliverable-{Guid.NewGuid():N}",
                kind = "Webhook",
                targetUrl = "https://example.invalid/hook",
                eventTypeNames = new[] { eventTypeName },
                isDisabled = true,
            }
        );

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        string body = await response.Content.ReadAsStringAsync();
        Assert.Contains("DnsZoneChanged", body);
        Assert.Contains("TrustAnchorRollover", body);
    }

    /// <summary>
    ///     Rejects invalid delivery events on replace and patch and verifies the live channel
    ///     remains unchanged.
    /// </summary>
    [Theory]
    [MemberData(nameof(UndeliverableEventTypeNames))]
    public async Task ReplaceAndPatch_WithAnUndeliverableEventTypeName_ReturnBadRequestAndKeepTheChannel(
        string eventTypeName
    )
    {
        HttpClient client = await CreateAuthenticatedClientAsync();
        string name = $"keep-{Guid.NewGuid():N}";
        HttpResponseMessage createResponse = await client.PostAsJsonAsync(
            "/api/notification-channels",
            new
            {
                name,
                kind = "Webhook",
                targetUrl = "https://example.invalid/hook",
                eventTypeNames = new[] { "DnsZoneChanged" },
                isDisabled = true,
            }
        );
        Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);
        NotificationChannelCreateResponse created =
            await createResponse.Content.ReadFromJsonAsync<NotificationChannelCreateResponse>();

        try
        {
            HttpResponseMessage putResponse = await client.PutAsJsonAsync(
                $"/api/notification-channels/{created.Channel.Id}",
                new
                {
                    name,
                    kind = "Webhook",
                    targetUrl = "https://example.invalid/hook",
                    eventTypeNames = new[] { eventTypeName },
                    maxDeliveryAttempts = 5,
                    isDisabled = true,
                }
            );
            Assert.Equal(HttpStatusCode.BadRequest, putResponse.StatusCode);

            HttpResponseMessage patchResponse = await client.SendAsync(
                PatchRequest(
                    $"/api/notification-channels/{created.Channel.Id}",
                    new { eventTypeNames = new[] { eventTypeName } }
                )
            );
            Assert.Equal(HttpStatusCode.BadRequest, patchResponse.StatusCode);

            NotificationChannelDetail fetched =
                await client.GetFromJsonAsync<NotificationChannelDetail>(
                    $"/api/notification-channels/{created.Channel.Id}"
                );
            Assert.Equal(["DnsZoneChanged"], fetched.EventTypeNames);
        }
        finally
        {
            await client.DeleteAsync($"/api/notification-channels/{created.Channel.Id}");
        }
    }

    /// <summary>
    ///     Allows channel creation with the complete list of event names supported for delivery.
    /// </summary>
    [Fact]
    public async Task Create_WithEveryDeliverableEventTypeName_ReturnsCreated()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();
        string[] names =
        [
            "DnsZoneChanged",
            "DnsCacheEvicted",
            "DnssecZoneResigningCompleted",
            "AcmeCertificateRenewalSucceeded",
            "AcmeCertificateRenewalFailed",
            "CloudDnsZoneSyncFailed",
            "TrustAnchorRollover",
        ];

        HttpResponseMessage response = await client.PostAsJsonAsync(
            "/api/notification-channels",
            new
            {
                name = $"all-types-{Guid.NewGuid():N}",
                kind = "Webhook",
                targetUrl = "https://example.invalid/hook",
                eventTypeNames = names,
                isDisabled = true,
            }
        );

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        NotificationChannelCreateResponse created =
            await response.Content.ReadFromJsonAsync<NotificationChannelCreateResponse>();
        await client.DeleteAsync($"/api/notification-channels/{created.Channel.Id}");
    }

    /// <summary>Limits webhook targets to HTTP or HTTPS URLs.</summary>
    [Fact]
    public async Task Create_WithANonHttpTargetUrl_ReturnsBadRequest()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();

        HttpResponseMessage response = await client.PostAsJsonAsync(
            "/api/notification-channels",
            new
            {
                name = $"badurl-{Guid.NewGuid():N}",
                kind = "Webhook",
                targetUrl = "not-a-url-at-all",
                eventTypeNames = new[] { "DnsZoneChanged" },
            }
        );

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    /// <summary>Requires a bearer token when that authentication mode is selected.</summary>
    [Fact]
    public async Task Create_WithBearerAuthModeAndNoBearerToken_ReturnsBadRequest()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();

        HttpResponseMessage response = await client.PostAsJsonAsync(
            "/api/notification-channels",
            new
            {
                name = $"noauth-{Guid.NewGuid():N}",
                kind = "Webhook",
                targetUrl = "https://example.invalid/hook",
                eventTypeNames = new[] { "DnsZoneChanged" },
                authMode = "Bearer",
            }
        );

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    /// <summary>Requires authentication before enumerating notification channels.</summary>
    [Fact]
    public async Task List_WithoutAToken_ReturnsUnauthorized()
    {
        HttpClient client = factory.CreateClient();

        HttpResponseMessage response = await client.GetAsync("/api/notification-channels");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    /// <summary>
    ///     Retrieves persisted delivery attempts for the selected channel and checks the page
    ///     ordering.
    /// </summary>
    [Fact]
    public async Task ListDeliveries_ForAnExistingChannel_ReturnsItsPersistedHistory()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();
        string name = $"delivery-history-{Guid.NewGuid():N}";

        // Create a subscription through the API, as an operator would; the attempt rows below
        // refer to its identifier. It is disabled: an enabled one would also receive a delivery
        // row for every zone change another test makes in parallel, and the count below would
        // vary.
        HttpResponseMessage createResponse = await client.PostAsJsonAsync(
            "/api/notification-channels",
            new
            {
                name,
                kind = "Webhook",
                targetUrl = "https://example.invalid/hook",
                eventTypeNames = new[] { "DnsZoneChanged" },
                isDisabled = true,
            }
        );
        Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);
        NotificationChannelCreateResponse created =
            await createResponse.Content.ReadFromJsonAsync<NotificationChannelCreateResponse>();

        // Save two delivery-attempt rows through the repository, in the shape
        // NotificationDeliveryService and NotificationDeliveryRetrySweepService write, and check what the
        // endpoint returns.
        Guid succeededAttemptId = Guid.NewGuid();
        Guid pendingAttemptId = Guid.NewGuid();
        using (IServiceScope scope = factory.Services.CreateScope())
        {
            INotificationDeliveryRepository attemptRepository =
                scope.ServiceProvider.GetRequiredService<INotificationDeliveryRepository>();
            IUnitOfWork unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

            await attemptRepository.AddAsync(
                new NotificationDeliveryEntity
                {
                    Id = succeededAttemptId,
                    CreatedAtUtc = DateTimeOffset.UtcNow.AddMinutes(-5),
                    ChannelId = created.Channel.Id,
                    ChannelName = name,
                    ChannelKind = NotificationChannelKindEnum.Webhook,
                    EventTypeName = "DnsZoneChanged",
                    Payload = """{"eventType":"DnsZoneChanged"}""",
                    Status = NotificationDeliveryStatusEnum.Succeeded,
                    AttemptCount = 1,
                    MaxAttempts = 5,
                    LastAttemptedAtUtc = DateTimeOffset.UtcNow.AddMinutes(-5),
                    LastHttpStatusCode = 200,
                    CompletedAtUtc = DateTimeOffset.UtcNow.AddMinutes(-5),
                }
            );
            await attemptRepository.AddAsync(
                new NotificationDeliveryEntity
                {
                    Id = pendingAttemptId,
                    CreatedAtUtc = DateTimeOffset.UtcNow,
                    ChannelId = created.Channel.Id,
                    ChannelName = name,
                    ChannelKind = NotificationChannelKindEnum.Webhook,
                    EventTypeName = "DnsZoneChanged",
                    Payload = """{"eventType":"DnsZoneChanged"}""",
                    Status = NotificationDeliveryStatusEnum.Pending,
                    AttemptCount = 1,
                    MaxAttempts = 5,
                    LastAttemptedAtUtc = DateTimeOffset.UtcNow,
                    NextRetryDueUtc = DateTimeOffset.UtcNow.AddDays(1),
                    LastHttpStatusCode = 503,
                    LastErrorMessage = "Service Unavailable",
                }
            );
            await unitOfWork.SaveChangesAsync();
        }

        HttpResponseMessage historyResponse = await client.GetAsync(
            $"/api/notification-channels/{created.Channel.Id}/deliveries"
        );
        historyResponse.EnsureSuccessStatusCode();
        PagedResult<NotificationDeliveryDetail> page =
            await historyResponse.Content.ReadFromJsonAsync<
                PagedResult<NotificationDeliveryDetail>
            >();

        Assert.Equal(2, page.TotalCount);
        // Newest first.
        Assert.Equal(pendingAttemptId, page.Items[0].Id);
        Assert.Equal(created.Channel.Id, page.Items[0].ChannelId);
        Assert.Equal(name, page.Items[0].ChannelName);
        Assert.Equal(NotificationChannelKindEnum.Webhook, page.Items[0].ChannelKind);
        Assert.Equal("""{"eventType":"DnsZoneChanged"}""", page.Items[0].Payload);
        Assert.Equal(NotificationDeliveryStatusEnum.Pending, page.Items[0].Status);
        Assert.Equal(1, page.Items[0].AttemptCount);
        Assert.Equal(503, page.Items[0].LastHttpStatusCode);
        Assert.Equal("Service Unavailable", page.Items[0].LastErrorMessage);
        Assert.NotNull(page.Items[0].NextRetryDueUtc);

        Assert.Equal(succeededAttemptId, page.Items[1].Id);
        Assert.Equal(NotificationDeliveryStatusEnum.Succeeded, page.Items[1].Status);
        Assert.Equal(200, page.Items[1].LastHttpStatusCode);
        Assert.NotNull(page.Items[1].CompletedAtUtc);
        using HttpResponseMessage delete = await client.DeleteAsync(
            $"{ChannelsPath}/{created.Channel.Id}"
        );
        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
    }

    /// <summary>Reports a missing channel before providing delivery history.</summary>
    [Fact]
    public async Task ListDeliveries_ForAMissingChannel_ReturnsNotFound()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();

        HttpResponseMessage response = await client.GetAsync(
            $"/api/notification-channels/{Guid.NewGuid()}/deliveries"
        );

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    /// <summary>Requires authentication before returning delivery history.</summary>
    [Fact]
    public async Task ListDeliveries_WithoutAToken_ReturnsUnauthorized()
    {
        HttpClient client = factory.CreateClient();

        HttpResponseMessage response = await client.GetAsync(
            $"/api/notification-channels/{Guid.NewGuid()}/deliveries"
        );

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    /// <summary>Exercises both kinds in a filtered list and updates an email channel by its identifier.</summary>
    [Fact]
    public async Task EmailLifecycle_CreateListGetReplacePatchAndDelete_WorksEndToEnd()
    {
        using HttpClient client = await CreateAuthenticatedClientAsync();
        string name = $"mail-{Guid.NewGuid():N}";
        NotificationChannelCreateResponse created = await CreateEmailChannelAsync(client, name);
        string path = $"{ChannelsPath}/{created.Channel.Id}";

        try
        {
            Assert.Equal(NotificationChannelKindEnum.Email, created.Channel.Kind);
            Assert.Equal(2, created.Channel.MaxDeliveryAttempts);
            Assert.Null(created.Channel.AuthMode);
            Assert.Null(created.Channel.TargetUrl);
            Assert.Null(created.Channel.PayloadTemplate);
            Assert.Null(created.Channel.PayloadContentType);
            Assert.False(created.Channel.HasHmacSigningSecret);
            Assert.Null(created.AuthCredentials);
            Assert.Null(created.HmacSigningSecret);
            Assert.Equal(["recipient@example.invalid"], created.Channel.EmailRecipients);

            foreach (string query in new[] { "", "?kind=Email" })
            {
                (PagedResult<NotificationChannelDetail> page, _) = await FindPageContainingAsync(
                    client,
                    query,
                    created.Channel.Id
                );
                Assert.Contains(page.Items, item => item.Id == created.Channel.Id);
            }

            PagedResult<NotificationChannelDetail> webhooks = await client.GetFromJsonAsync<
                PagedResult<NotificationChannelDetail>
            >($"{ChannelsPath}?kind=Webhook");
            Assert.DoesNotContain(webhooks.Items, item => item.Id == created.Channel.Id);
            Assert.All(
                webhooks.Items,
                item => Assert.Equal(NotificationChannelKindEnum.Webhook, item.Kind)
            );

            var proposedWebhook = new
            {
                name,
                kind = "Webhook",
                targetUrl = "https://example.invalid/hook",
                eventTypeNames = new[] { "DnsZoneChanged" },
                isDisabled = true,
            };
            using HttpResponseMessage duplicate = await client.PostAsJsonAsync(
                ChannelsPath,
                proposedWebhook
            );
            Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
            using HttpResponseMessage differentKind = await client.PutAsJsonAsync(
                path,
                proposedWebhook
            );
            Assert.Equal(HttpStatusCode.BadRequest, differentKind.StatusCode);
            using HttpRequestMessage kindPatch = PatchRequest(path, new { kind = "Webhook" });
            using HttpResponseMessage rejectedPatch = await client.SendAsync(kindPatch);
            Assert.Equal(HttpStatusCode.BadRequest, rejectedPatch.StatusCode);

            using HttpResponseMessage replace = await client.PutAsJsonAsync(
                path,
                new
                {
                    name,
                    kind = "Email",
                    eventTypeNames = new[] { "DnsCacheEvicted" },
                    emailRecipients = new[] { "replacement@example.invalid" },
                    emailSubjectTemplate = "Cache eviction",
                    emailBodyTemplate = "<p>{{eventType}}</p>",
                    maxDeliveryAttempts = 1,
                    isDisabled = true,
                }
            );
            Assert.Equal(HttpStatusCode.NoContent, replace.StatusCode);

            using HttpRequestMessage patchRequest = PatchRequest(
                path,
                new { emailSubjectTemplate = "New subject" }
            );
            using HttpResponseMessage patch = await client.SendAsync(patchRequest);
            Assert.Equal(HttpStatusCode.NoContent, patch.StatusCode);

            NotificationChannelDetail fetched =
                await client.GetFromJsonAsync<NotificationChannelDetail>(path);
            Assert.Equal(created.Channel.Id, fetched.Id);
            Assert.Equal(NotificationChannelKindEnum.Email, fetched.Kind);
            Assert.Equal(["replacement@example.invalid"], fetched.EmailRecipients);
            Assert.Equal(["DnsCacheEvicted"], fetched.EventTypeNames);
            Assert.Equal("New subject", fetched.EmailSubjectTemplate);
            Assert.Equal("<p>{{eventType}}</p>", fetched.EmailBodyTemplate);
            Assert.Equal(1, fetched.MaxDeliveryAttempts);

            PagedResult<NotificationDeliveryDetail> history = await client.GetFromJsonAsync<
                PagedResult<NotificationDeliveryDetail>
            >($"{path}/deliveries");
            Assert.Empty(history.Items);
        }
        finally
        {
            using HttpResponseMessage delete = await client.DeleteAsync(path);
            Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        }

        using HttpResponseMessage removed = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.NotFound, removed.StatusCode);
    }

    /// <summary>Validates kind-specific fields, template placeholders and recipient limits.</summary>
    [Theory]
    [InlineData("targetUrl", "\"https://example.invalid/webhook\"")]
    [InlineData("authMode", "\"None\"")]
    [InlineData("payloadTemplate", "\"{{eventType}}\"")]
    [InlineData("emailRecipients", "[]")]
    [InlineData("emailRecipients", "[\"not-an-address\"]")]
    [InlineData("emailSubjectTemplate", "\"\"")]
    [InlineData("emailBodyTemplate", "\"{{event.nope}}\"")]
    public async Task Create_WithInvalidEmailFields_ReturnsBadRequest(string field, string json)
    {
        using HttpClient client = await CreateAuthenticatedClientAsync();
        Dictionary<string, object> body = EmailRequest($"mail-invalid-{Guid.NewGuid():N}");
        body[field] = JsonSerializer.Deserialize<JsonElement>(json);

        using HttpResponseMessage response = await client.PostAsJsonAsync(ChannelsPath, body);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    /// <summary>The API rejects invalid webhook fields even if URL and event names are valid.</summary>
    [Theory]
    [InlineData("emailRecipients", "[\"recipient@example.invalid\"]")]
    [InlineData("payloadTemplate", "\"{{event.nope}}\"")]
    public async Task Create_WithInvalidWebhookFields_ReturnsBadRequest(string field, string json)
    {
        using HttpClient client = await CreateAuthenticatedClientAsync();
        Dictionary<string, object> body = new()
        {
            ["name"] = $"webhook-invalid-{Guid.NewGuid():N}",
            ["kind"] = "Webhook",
            ["targetUrl"] = "https://example.invalid/hook",
            ["eventTypeNames"] = new[] { "DnsZoneChanged" },
            ["isDisabled"] = true,
            [field] = JsonSerializer.Deserialize<JsonElement>(json),
        };

        using HttpResponseMessage response = await client.PostAsJsonAsync(ChannelsPath, body);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    /// <summary>The recipient limit is inclusive and validated independently of template syntax.</summary>
    [Fact]
    public async Task Create_WithTwentyOneEmailRecipients_ReturnsBadRequest()
    {
        using HttpClient client = await CreateAuthenticatedClientAsync();
        Dictionary<string, object> body = EmailRequest($"mail-over-limit-{Guid.NewGuid():N}");
        body["emailRecipients"] = Enumerable
            .Range(1, 21)
            .Select(index => $"recipient-{index}@example.invalid")
            .ToArray();

        using HttpResponseMessage response = await client.PostAsJsonAsync(ChannelsPath, body);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    /// <summary>The UI can read every deliverable event name from the same catalog as validation.</summary>
    [Fact]
    public async Task GetEventTypes_ForAnAuthorizedCaller_ReturnsTheDeliverableCatalog()
    {
        using HttpClient client = await CreateAuthenticatedClientAsync();

        string[] names = await client.GetFromJsonAsync<string[]>($"{ChannelsPath}/event-types");

        Assert.Contains("ClientDiscovered", names);
        Assert.Contains("ClientWentOffline", names);
        Assert.Contains("ClientCameOnline", names);
        Assert.Contains("ClientAddressChanged", names);
        Assert.Contains("DhcpLeaseChanged", names);
        Assert.Equal(
            NotificationEventCatalog.EventTypeNames.Order(StringComparer.Ordinal),
            names.Order(StringComparer.Ordinal)
        );
    }

    /// <summary>Clients see a 404 for the removed route.</summary>
    [Fact]
    public async Task List_OnTheRemovedWebhooksRoute_ReturnsNotFound()
    {
        using HttpClient client = await CreateAuthenticatedClientAsync();

        using HttpResponseMessage response = await client.GetAsync("/api/webhooks");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    /// <summary>A manual test returns the sender outcome even on a disabled channel and creates no delivery row.</summary>
    [Fact]
    public async Task SendTest_ForADisabledEmailChannelWithNoSmtp_ReturnsTheOutcomeAndKeepsHistoryEmpty()
    {
        using WebApplicationFactory<Program> host = factory.CreateSecondHost(builder =>
            builder.ConfigureTestServices(services =>
                services.PostConfigure<EmailSenderOptions>(options => options.SmtpHost = null)
            )
        );
        using HttpClient client = await AuthenticateAsync(
            host.CreateClient(),
            NinlilDnsWebApplicationFactory.AdminUserName,
            NinlilDnsWebApplicationFactory.AdminPassword
        );
        NotificationChannelCreateResponse created = await CreateEmailChannelAsync(
            client,
            $"mail-test-{Guid.NewGuid():N}"
        );
        string path = $"{ChannelsPath}/{created.Channel.Id}";

        try
        {
            using HttpResponseMessage response = await client.PostAsync($"{path}/test", null);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            DeliveryAttemptOutcome outcome =
                await response.Content.ReadFromJsonAsync<DeliveryAttemptOutcome>();
            Assert.False(outcome.Success);
            Assert.True(outcome.IsPermanent);
            Assert.Null(outcome.StatusCode);
            Assert.Equal("SMTP is not configured", outcome.ErrorMessage);

            PagedResult<NotificationDeliveryDetail> history = await client.GetFromJsonAsync<
                PagedResult<NotificationDeliveryDetail>
            >($"{path}/deliveries");
            Assert.Empty(history.Items);
        }
        finally
        {
            await client.DeleteAsync(path);
        }
    }

    /// <summary>Restricts reads and writes independently for authenticated ordinary users.</summary>
    [Theory]
    [InlineData("notifications:read", HttpStatusCode.OK, HttpStatusCode.Forbidden)]
    [InlineData("notifications:write", HttpStatusCode.Forbidden, HttpStatusCode.Created)]
    public async Task Access_WithOneNotificationPermission_OnlyGrantsTheMatchingActions(
        string permission,
        HttpStatusCode expectedRead,
        HttpStatusCode expectedCreate
    )
    {
        using HttpClient admin = await CreateAuthenticatedClientAsync();
        string name = $"notification-user-{Guid.NewGuid():N}";
        const string password = "Notification-Test-Password-1234!";
        using HttpResponseMessage createUser = await admin.PostAsJsonAsync(
            "/api/users",
            new CreateUserRequest(name, password, $"{name}@localhost.local", "Notification Test")
        );
        createUser.EnsureSuccessStatusCode();
        UserSummary user = await createUser.Content.ReadFromJsonAsync<UserSummary>();
        using HttpResponseMessage grant = await admin.PostAsJsonAsync(
            $"/api/users/{user.Id}/permissions",
            new UserPermissionRequest(permission)
        );
        Assert.Equal(HttpStatusCode.NoContent, grant.StatusCode);

        NotificationChannelCreateResponse existing = await CreateEmailChannelAsync(
            admin,
            $"mail-permissions-{Guid.NewGuid():N}"
        );
        string path = $"{ChannelsPath}/{existing.Channel.Id}";

        try
        {
            using HttpClient caller = await AuthenticateAsync(
                factory.CreateClient(),
                name,
                password
            );
            foreach (
                string resource in new[]
                {
                    ChannelsPath,
                    $"{ChannelsPath}/event-types",
                    path,
                    $"{path}/deliveries",
                }
            )
            {
                using HttpResponseMessage read = await caller.GetAsync(resource);
                Assert.Equal(expectedRead, read.StatusCode);
            }

            using HttpResponseMessage create = await caller.PostAsJsonAsync(
                ChannelsPath,
                EmailRequest($"mail-permissions-{Guid.NewGuid():N}")
            );
            Assert.Equal(expectedCreate, create.StatusCode);

            if (expectedCreate == HttpStatusCode.Created)
            {
                NotificationChannelCreateResponse created =
                    await create.Content.ReadFromJsonAsync<NotificationChannelCreateResponse>();
                using HttpResponseMessage delete = await caller.DeleteAsync(
                    $"{ChannelsPath}/{created.Channel.Id}"
                );
                Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
            }
            else
            {
                using HttpResponseMessage test = await caller.PostAsync($"{path}/test", null);
                Assert.Equal(HttpStatusCode.Forbidden, test.StatusCode);
                using HttpResponseMessage delete = await caller.DeleteAsync(path);
                Assert.Equal(HttpStatusCode.Forbidden, delete.StatusCode);
            }
        }
        finally
        {
            await admin.DeleteAsync(path);
            await admin.DeleteAsync($"/api/users/{user.Id}");
        }
    }

    private static Dictionary<string, object> EmailRequest(string name) =>
        new()
        {
            ["name"] = name,
            ["kind"] = "Email",
            ["eventTypeNames"] = new[] { "DnsZoneChanged" },
            ["emailRecipients"] = new[] { "recipient@example.invalid" },
            ["emailSubjectTemplate"] = "Zone change",
            ["emailBodyTemplate"] = "<p>Zone {{event.zoneName}} changed</p>",
            ["isDisabled"] = true,
        };

    private static async Task<NotificationChannelCreateResponse> CreateEmailChannelAsync(
        HttpClient client,
        string name
    )
    {
        using HttpResponseMessage response = await client.PostAsJsonAsync(
            ChannelsPath,
            EmailRequest(name)
        );
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        return await response.Content.ReadFromJsonAsync<NotificationChannelCreateResponse>();
    }

    private static async Task<(
        PagedResult<NotificationChannelDetail> Page,
        string Body
    )> FindPageContainingAsync(HttpClient client, string query, Guid channelId)
    {
        int skip = 0;
        string separator = query.Length == 0 ? "?" : "&";
        while (true)
        {
            using HttpResponseMessage response = await client.GetAsync(
                $"{ChannelsPath}{query}{separator}skip={skip}&take=100"
            );
            response.EnsureSuccessStatusCode();
            string body = await response.Content.ReadAsStringAsync();
            PagedResult<NotificationChannelDetail> page = JsonSerializer.Deserialize<
                PagedResult<NotificationChannelDetail>
            >(body, JsonSerializerOptions.Web);
            Assert.Equal(skip, page.Skip);
            if (page.Items.Any(item => item.Id == channelId))
                return (page, body);

            Assert.NotEmpty(page.Items);
            skip += page.Items.Count;
            Assert.True(skip < page.TotalCount, $"Channel {channelId} is absent from the list.");
        }
    }
}
