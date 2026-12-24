using Microsoft.Extensions.DependencyInjection;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Data.Integration.Tests.Fixtures;

// Define our namespace.
namespace Ninlil.Dns.Data.Integration.Tests.Repository;

/// <summary>Checks address policy persistence across repository scopes on a fresh database.</summary>
public abstract class RecordAnswerPolicyTestsBase(EngineFixtureBase fixture)
{
    /// <summary>Deleting a referenced group preserves its identifier until the operator clears it.</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task SaveChangesAsync_GroupRemoved_HoldsPolicyUntilExplicitlyCleared(
        bool hasGroup,
        bool hasPriority
    )
    {
        await using EngineDatabase database = await fixture.CreateDatabaseAsync();
        Guid zoneId = Guid.NewGuid();
        Guid groupId = Guid.NewGuid();
        Guid recordId = Guid.NewGuid();
        Guid? expectedGroup = hasGroup ? groupId : null;
        int? expectedPriority = hasPriority ? 0 : null;

        await using (AsyncServiceScope seed = database.Services.CreateAsyncScope())
        {
            IServiceProvider services = seed.ServiceProvider;
            await services
                .GetRequiredService<IZoneRepository>()
                .AddAsync(
                    new ZoneEntity
                    {
                        Id = zoneId,
                        Name = "policy.example",
                        Type = ZoneTypeEnum.Primary,
                        CreatedAtUtc = DateTimeOffset.UtcNow,
                    }
                );
            await services
                .GetRequiredService<IDnsClientGroupRepository>()
                .AddAsync(
                    new DnsClientGroupEntity
                    {
                        Id = groupId,
                        Name = "Office",
                        CreatedAtUtc = DateTimeOffset.UtcNow,
                    }
                );
            await services
                .GetRequiredService<IRecordRepository>()
                .AddAsync(
                    new RecordEntity
                    {
                        Id = recordId,
                        ZoneId = zoneId,
                        Name = "host.policy.example",
                        Type = DnsResourceRecordTypeEnum.A,
                        DataJson = """{"address":"192.0.2.12"}""",
                        TimeToLiveSeconds = 300,
                        CreatedAtUtc = DateTimeOffset.UtcNow,
                        ClientGroupId = expectedGroup,
                        FailoverPriority = expectedPriority,
                        IsDisabled = true,
                    }
                );
            await services.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        }

        await using (AsyncServiceScope remove = database.Services.CreateAsyncScope())
        {
            IServiceProvider services = remove.ServiceProvider;
            IDnsClientGroupRepository groups =
                services.GetRequiredService<IDnsClientGroupRepository>();
            DnsClientGroupEntity group = await groups.GetByIdAsync(groupId);
            Assert.NotNull(group);
            groups.Remove(group);
            await services.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        }

        await using (AsyncServiceScope clear = database.Services.CreateAsyncScope())
        {
            IServiceProvider services = clear.ServiceProvider;
            Assert.Null(
                await services.GetRequiredService<IDnsClientGroupRepository>().GetByIdAsync(groupId)
            );
            IRecordRepository records = services.GetRequiredService<IRecordRepository>();
            Assert.True(await records.AnyWithAnswerPolicyAsync(zoneId));
            Assert.False(await records.AnyWithAnswerPolicyAsync(Guid.NewGuid()));
            RecordEntity record = await records.GetByIdAsync(recordId);
            Assert.NotNull(record);
            Assert.Equal(expectedGroup, record.ClientGroupId);
            Assert.Equal(expectedPriority, record.FailoverPriority);
            Assert.True(record.HasAnswerPolicy());
            record.ClientGroupId = null;
            record.FailoverPriority = null;
            records.Update(record);
            await services.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        }

        await using AsyncServiceScope read = database.Services.CreateAsyncScope();
        IRecordRepository saved = read.ServiceProvider.GetRequiredService<IRecordRepository>();
        Assert.False(await saved.AnyWithAnswerPolicyAsync(zoneId));
        RecordEntity cleared = await saved.GetByIdAsync(recordId);
        Assert.NotNull(cleared);
        Assert.Null(cleared.ClientGroupId);
        Assert.Null(cleared.FailoverPriority);
        Assert.False(cleared.HasAnswerPolicy());
    }
}

/// <summary>Exercises address policy persistence on SQLite.</summary>
[Collection(SqliteCollection.Name)]
public sealed class SqliteRecordAnswerPolicyTests(SqliteEngineFixture fixture)
    : RecordAnswerPolicyTestsBase(fixture);

/// <summary>Exercises address policy persistence on PostgreSQL.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class PostgreSqlRecordAnswerPolicyTests(PostgreSqlEngineFixture fixture)
    : RecordAnswerPolicyTestsBase(fixture);

/// <summary>Exercises address policy persistence on MySQL.</summary>
[Collection(MySqlCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class MySqlRecordAnswerPolicyTests(MySqlEngineFixture fixture)
    : RecordAnswerPolicyTestsBase(fixture);

/// <summary>Exercises address policy persistence on SQL Server.</summary>
[Collection(SqlServerCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class SqlServerRecordAnswerPolicyTests(SqlServerEngineFixture fixture)
    : RecordAnswerPolicyTestsBase(fixture);

/// <summary>Exercises address policy persistence on MongoDB.</summary>
[Collection(MongoDbCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class MongoDbRecordAnswerPolicyTests(MongoDbEngineFixture fixture)
    : RecordAnswerPolicyTestsBase(fixture);
