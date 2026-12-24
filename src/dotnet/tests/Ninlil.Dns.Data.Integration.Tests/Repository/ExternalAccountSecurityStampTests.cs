using Microsoft.Extensions.DependencyInjection;
using Ninlil.Dns.Common.Exceptions;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Data.Integration.Tests.Fixtures;

// Define our namespace.
namespace Ninlil.Dns.Data.Integration.Tests.Repository;

/// <summary>
///     Exercises the stamp rotation that accompanies an external account role change. Separate
///     scopes model an administrator editing the account while the directory bind is in flight.
/// </summary>
public abstract class ExternalAccountSecurityStampTestsBase(EngineFixtureBase fixture)
{
    /// <summary>A stale credential snapshot cannot restore an earlier password or re-enable an account.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RotateExternalSecurityStampAsync_ConcurrentCredentialChange_RefusesTheOldSnapshot(
        bool disable
    )
    {
        await using EngineDatabase database = await fixture.CreateDatabaseAsync();
        Guid id = await SeedAsync(database);
        await using AsyncServiceScope reader = database.Services.CreateAsyncScope();
        IUserRepository users = reader.ServiceProvider.GetRequiredService<IUserRepository>();
        UserEntity before = await users.GetByIdAsync(id);
        await using (AsyncServiceScope writer = database.Services.CreateAsyncScope())
        {
            IUserRepository store = writer.ServiceProvider.GetRequiredService<IUserRepository>();
            UserEntity saved = await store.GetByIdAsync(id);
            saved.IsDisabled = disable;
            if (!disable)
                saved.SecurityStamp = "admin-stamp";
            store.Update(saved);
            await writer.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        }

        await Assert.ThrowsAsync<ConflictException>(async () =>
        {
            await using IUnitOfWorkTransaction tx = await BeginAsync(reader);
            await users.RotateExternalSecurityStampAsync(
                before,
                "directory-stamp",
                DateTimeOffset.UtcNow
            );
            await reader.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
            if (tx is not null)
                await tx.CommitAsync();
        });
        await using AsyncServiceScope verify = database.Services.CreateAsyncScope();
        UserEntity current = await verify
            .ServiceProvider.GetRequiredService<IUserRepository>()
            .GetByIdAsync(id);
        Assert.Equal(disable, current.IsDisabled);
        Assert.Equal(disable ? "initial" : "admin-stamp", current.SecurityStamp);
    }

    /// <summary>A local directory update advances the account revision and preserves concurrent profile edits.</summary>
    [Fact]
    public async Task RotateExternalSecurityStampAsync_ConcurrentProfileChange_PreservesTheCurrentFields()
    {
        await using EngineDatabase database = await fixture.CreateDatabaseAsync();
        Guid id = await SeedAsync(database);
        await using AsyncServiceScope reader = database.Services.CreateAsyncScope();
        IUserRepository users = reader.ServiceProvider.GetRequiredService<IUserRepository>();
        UserEntity before = await users.GetByIdAsync(id);
        await using (AsyncServiceScope writer = database.Services.CreateAsyncScope())
        {
            IUserRepository store = writer.ServiceProvider.GetRequiredService<IUserRepository>();
            UserEntity saved = await store.GetByIdAsync(id);
            saved.DisplayName = "Updated by administrator";
            saved.OriginatingNodeId = Guid.NewGuid();
            store.Update(saved);
            await writer.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        }

        await using (IUnitOfWorkTransaction tx = await BeginAsync(reader))
        {
            await users.RotateExternalSecurityStampAsync(
                before,
                "directory-stamp",
                DateTimeOffset.UtcNow
            );
            await reader.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
            if (tx is not null)
                await tx.CommitAsync();
        }

        await using AsyncServiceScope verify = database.Services.CreateAsyncScope();
        UserEntity current = await verify
            .ServiceProvider.GetRequiredService<IUserRepository>()
            .GetByIdAsync(id);
        Assert.Equal("Updated by administrator", current.DisplayName);
        Assert.Equal("directory-stamp", current.SecurityStamp);
        Assert.NotNull(current.UpdatedAtUtc);
        Assert.Null(current.OriginatingNodeId);
    }

    private static async Task<Guid> SeedAsync(EngineDatabase database)
    {
        await using AsyncServiceScope scope = database.Services.CreateAsyncScope();
        UserEntity user = new()
        {
            Id = Guid.NewGuid(),
            UserName = "directory-user",
            NormalizedUserName = "DIRECTORY-USER",
            CreatedAtUtc = DateTimeOffset.UtcNow,
            SecurityStamp = "initial",
            ExternalIdentityProvider = "Ldap",
            ExternalSubjectId = "test-entry",
        };
        await scope.ServiceProvider.GetRequiredService<IUserRepository>().AddAsync(user);
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        return user.Id;
    }

    private static async Task<IUnitOfWorkTransaction> BeginAsync(AsyncServiceScope scope)
    {
        IUnitOfWorkTransactionFactory factory =
            scope.ServiceProvider.GetService<IUnitOfWorkTransactionFactory>();
        return factory is null ? null : await factory.BeginAsync();
    }
}

/// <summary>Checks external account stamp rotation on Sqlite.</summary>
[Collection(SqliteCollection.Name)]
public sealed class SqliteExternalAccountSecurityStampTests(SqliteEngineFixture fixture)
    : ExternalAccountSecurityStampTestsBase(fixture);

/// <summary>Checks external account stamp rotation on PostgreSql.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class PostgreSqlExternalAccountSecurityStampTests(PostgreSqlEngineFixture fixture)
    : ExternalAccountSecurityStampTestsBase(fixture);

/// <summary>Checks external account stamp rotation on MySql.</summary>
[Collection(MySqlCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class MySqlExternalAccountSecurityStampTests(MySqlEngineFixture fixture)
    : ExternalAccountSecurityStampTestsBase(fixture);

/// <summary>Checks external account stamp rotation on SqlServer.</summary>
[Collection(SqlServerCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class SqlServerExternalAccountSecurityStampTests(SqlServerEngineFixture fixture)
    : ExternalAccountSecurityStampTestsBase(fixture);

/// <summary>Checks external account stamp rotation on MongoDb.</summary>
[Collection(MongoDbCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class MongoDbExternalAccountSecurityStampTests(MongoDbEngineFixture fixture)
    : ExternalAccountSecurityStampTestsBase(fixture);
