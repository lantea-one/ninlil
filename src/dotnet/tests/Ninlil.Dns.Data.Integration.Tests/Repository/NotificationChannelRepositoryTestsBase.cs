using Microsoft.Extensions.DependencyInjection;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Data.Integration.Tests.Fixtures;

// Define our namespace.
namespace Ninlil.Dns.Data.Integration.Tests.Repository;

/// <summary>
///     Exercises channel storage and kind filters on fresh databases across all providers.
/// </summary>
public abstract class NotificationChannelRepositoryTestsBase(EngineFixtureBase fixture)
{
    /// <summary>
    ///     The channel kind filters the result before paging and only e-mail fields
    ///     survive a round-trip of a channel created without webhook settings.
    /// </summary>
    [Fact]
    public async Task SearchAsync_WithEmailKind_PreservesRecipientsAndFiltersBeforePaging()
    {
        await using EngineDatabase database = await fixture.CreateDatabaseAsync();
        Guid id = Guid.NewGuid();
        List<string> recipients = ["primary@example.org", "secondary@example.org"];
        await using (AsyncServiceScope write = database.Services.CreateAsyncScope())
        {
            INotificationChannelRepository repository =
                write.ServiceProvider.GetRequiredService<INotificationChannelRepository>();
            await repository.AddAsync(
                new NotificationChannelEntity
                {
                    Id = Guid.NewGuid(),
                    Name = "A webhook",
                    CreatedAtUtc = DateTimeOffset.UtcNow,
                    TargetUrl = "https://receiver.example/",
                    AuthMode = WebhookAuthModeEnum.None,
                    EventTypeNames = ["ZoneCreated"],
                }
            );
            await repository.AddAsync(
                new NotificationChannelEntity
                {
                    Id = id,
                    Name = "B mail",
                    CreatedAtUtc = DateTimeOffset.UtcNow,
                    Kind = NotificationChannelKindEnum.Email,
                    EmailRecipients = recipients,
                    EventTypeNames = ["ZoneCreated"],
                    EmailSubjectTemplate = "Subject",
                    EmailBodyTemplate = "Body",
                    MaxDeliveryAttempts = 2,
                }
            );
            await write.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        }

        await using AsyncServiceScope read = database.Services.CreateAsyncScope();
        INotificationChannelRepository reader =
            read.ServiceProvider.GetRequiredService<INotificationChannelRepository>();
        Assert.Equal(2, await reader.CountAsync());
        Assert.Equal(1, await reader.CountAsync(NotificationChannelKindEnum.Email));
        Assert.Equal(1, await reader.CountAsync(NotificationChannelKindEnum.Webhook));
        NotificationChannelEntity email = Assert.Single(
            await reader.SearchAsync(0, 1, NotificationChannelKindEnum.Email)
        );
        Assert.Equal(id, email.Id);
        Assert.Equal(NotificationChannelKindEnum.Email, email.Kind);
        Assert.Equal(recipients, email.EmailRecipients);
        Assert.Equal("Subject", email.EmailSubjectTemplate);
        Assert.Equal("Body", email.EmailBodyTemplate);
        Assert.Null(email.TargetUrl);
        Assert.Null(email.AuthMode);
        Assert.Empty(await reader.SearchAsync(1, 1, NotificationChannelKindEnum.Email));
    }
}

/// <summary>This class runs <see cref="NotificationChannelRepositoryTestsBase" /> on SQLite (no Docker).</summary>
[Collection(SqliteCollection.Name)]
public sealed class SqliteNotificationChannelRepositoryTests(SqliteEngineFixture fixture)
    : NotificationChannelRepositoryTestsBase(fixture);

/// <summary>This class runs <see cref="NotificationChannelRepositoryTestsBase" /> on PostgreSQL (Docker).</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class PostgreSqlNotificationChannelRepositoryTests(PostgreSqlEngineFixture fixture)
    : NotificationChannelRepositoryTestsBase(fixture);

/// <summary>This class runs <see cref="NotificationChannelRepositoryTestsBase" /> on MySQL (Docker).</summary>
[Collection(MySqlCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class MySqlNotificationChannelRepositoryTests(MySqlEngineFixture fixture)
    : NotificationChannelRepositoryTestsBase(fixture);

/// <summary>This class runs <see cref="NotificationChannelRepositoryTestsBase" /> on SQL Server (Docker).</summary>
[Collection(SqlServerCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class SqlServerNotificationChannelRepositoryTests(SqlServerEngineFixture fixture)
    : NotificationChannelRepositoryTestsBase(fixture);

/// <summary>
///     This class runs <see cref="NotificationChannelRepositoryTestsBase" /> on a MongoDB replica set (Docker).
/// </summary>
[Collection(MongoDbCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class MongoDbNotificationChannelRepositoryTests(MongoDbEngineFixture fixture)
    : NotificationChannelRepositoryTestsBase(fixture);

/// <summary>
///     This class runs <see cref="NotificationChannelRepositoryTestsBase" /> on a standalone MongoDB (Docker).
/// </summary>
[Collection(MongoDbStandaloneCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class MongoDbStandaloneNotificationChannelRepositoryTests(
    MongoDbStandaloneEngineFixture fixture
) : NotificationChannelRepositoryTestsBase(fixture);
