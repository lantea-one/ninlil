using MongoDB.Bson;
using MongoDB.Driver;
using Ninlil.Dns.Common.Exceptions;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;

// Define our namespace.
namespace Ninlil.Dns.Data.MongoDb.Repository;

/// <summary>
///     This class implements <see cref="IUserRepository" /> against MongoDB.
/// </summary>
/// <param name="context">The context to read collections from.</param>
/// <param name="changeTracker">The change tracker to stage writes onto.</param>
public class UserMongoRepository(NinlilDnsMongoContext context, MongoChangeTracker changeTracker)
    : MongoRepositoryBase<UserEntity>(context.Users, changeTracker),
        IUserRepository
{
    /// <inheritdoc />
    public override Task AddAsync(UserEntity user, CancellationToken stoppingToken = default)
    {
        user.TakeZoneGrantChange();
        return base.AddAsync(user, stoppingToken);
    }

    /// <inheritdoc />
    public override void Update(UserEntity user)
    {
        if (user.TakeZoneGrantChange())
        {
            base.Update(user);
            return;
        }

        ChangeTracker.Stage(
            typeof(UserEntity),
            (session, token) =>
            {
                // Preserve the grant from the current document in this atomic update. Identity
                // can write an account snapshot it read before an administrator changed the grant.
                const string grants = nameof(UserEntity.AllowedZoneIds);
                const string version = nameof(UserEntity.ZoneGrantVersion);
                BsonDocument replacement = user.ToBsonDocument();
                replacement.Remove(grants);
                replacement.Remove(version);
                PipelineDefinition<UserEntity, UserEntity> pipeline = new BsonDocument[]
                {
                    new(
                        "$replaceWith",
                        new BsonDocument(
                            "$mergeObjects",
                            new BsonArray
                            {
                                new BsonDocument("$literal", replacement),
                                new BsonDocument
                                {
                                    { grants, "$" + grants },
                                    { version, "$" + version },
                                },
                            }
                        )
                    ),
                };
                UpdateDefinition<UserEntity> update = Builders<UserEntity>.Update.Pipeline(
                    pipeline
                );
                return session is null
                    ? Collection.UpdateOneAsync(
                        row => row.Id == user.Id,
                        update,
                        cancellationToken: token
                    )
                    : Collection.UpdateOneAsync(
                        session,
                        row => row.Id == user.Id,
                        update,
                        cancellationToken: token
                    );
            }
        );
    }

    /// <inheritdoc />
    public async Task<(long Version, Guid[] Ids)?> ReadZoneGrantsAsync(
        Guid id,
        CancellationToken stoppingToken = default
    )
    {
        ProjectionDefinition<UserEntity> fields = Builders<UserEntity>
            .Projection.Include(user => user.ZoneGrantVersion)
            .Include(user => user.AllowedZoneIds);
        UserEntity policy = await Find(user => user.Id == id)
            .Project<UserEntity>(fields)
            .FirstOrDefaultAsync(stoppingToken);
        return policy is null ? null : (policy.ZoneGrantVersion, policy.AllowedZoneIds);
    }

    /// <inheritdoc />
    public async Task<bool> TryApplyZoneGrantsAsync(
        Guid id,
        Guid[] ids,
        Guid[] expectedIds,
        long expectedVersion,
        long version,
        CancellationToken stoppingToken = default
    )
    {
        context.EnsureWritable("Applying user zone grants");
        ArgumentOutOfRangeException.ThrowIfLessThan(version, expectedVersion);

        var filter = Builders<UserEntity>.Filter;
        FilterDefinition<UserEntity> revision = filter.Eq(
            user => user.ZoneGrantVersion,
            expectedVersion
        );
        if (expectedVersion == 0)
            revision |= filter.Exists(user => user.ZoneGrantVersion, false);
        FilterDefinition<UserEntity> matches =
            filter.Eq(user => user.Id, id)
            & revision
            & filter.Eq(user => user.AllowedZoneIds, expectedIds);

        var updates = Builders<UserEntity>.Update;
        UpdateDefinition<UserEntity> policy = ids is null
            ? updates.Unset(user => user.AllowedZoneIds)
            : updates.Set(user => user.AllowedZoneIds, ids);
        UpdateDefinition<UserEntity> update = updates.Combine(
            policy,
            updates.Set(user => user.ZoneGrantVersion, version)
        );

        UpdateResult result = ChangeTracker.ZoneWriteSession is { } session
            ? await Collection.UpdateOneAsync(
                session,
                matches,
                update,
                cancellationToken: stoppingToken
            )
            : await Collection.UpdateOneAsync(matches, update, cancellationToken: stoppingToken);
        return result.MatchedCount == 1;
    }

    /// <inheritdoc />
    public Task<UserEntity> FindByNormalizedUserNameAsync(
        string normalizedUserName,
        CancellationToken stoppingToken = default
    ) =>
        Collection
            .Find(user => user.NormalizedUserName == normalizedUserName)
            .FirstOrDefaultAsync(stoppingToken);

    /// <inheritdoc />
    public Task<UserEntity> FindByNormalizedEmailAsync(
        string normalizedEmail,
        CancellationToken stoppingToken = default
    ) =>
        Collection
            .Find(user => user.NormalizedEmail == normalizedEmail)
            .FirstOrDefaultAsync(stoppingToken);

    /// <inheritdoc />
    public Task<UserEntity> FindByExternalSubjectAsync(
        string provider,
        string subjectId,
        CancellationToken stoppingToken = default
    ) =>
        Collection
            .Find(user =>
                user.ExternalIdentityProvider == provider && user.ExternalSubjectId == subjectId
            )
            .FirstOrDefaultAsync(stoppingToken);

    /// <inheritdoc />
    public Task RotateExternalSecurityStampAsync(
        UserEntity user,
        string newStamp,
        DateTimeOffset modifiedAtUtc,
        CancellationToken stoppingToken = default
    )
    {
        stoppingToken.ThrowIfCancellationRequested();
        var filter = Builders<UserEntity>.Filter;
        FilterDefinition<UserEntity> matches =
            filter.Eq(row => row.Id, user.Id)
            & filter.Eq(row => row.ExternalIdentityProvider, user.ExternalIdentityProvider)
            & filter.Eq(row => row.ExternalSubjectId, user.ExternalSubjectId)
            & filter.Eq(row => row.SecurityStamp, user.SecurityStamp)
            & filter.Ne(row => row.IsDisabled, true);
        UpdateDefinition<UserEntity> update = Builders<UserEntity>
            .Update.Set(row => row.SecurityStamp, newStamp)
            .Set(row => row.UpdatedAtUtc, modifiedAtUtc)
            .Set(row => row.OriginatingNodeId, null);
        ChangeTracker.Stage(
            typeof(UserEntity),
            async (session, token) =>
            {
                UpdateResult result = session is null
                    ? await Collection.UpdateOneAsync(matches, update, cancellationToken: token)
                    : await Collection.UpdateOneAsync(
                        session,
                        matches,
                        update,
                        cancellationToken: token
                    );
                if (result.MatchedCount == 0)
                    throw new ConflictException("The account changed during directory sign-in.");
            }
        );
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<RoleEntity>> ListRolesAsync(
        Guid userId,
        CancellationToken stoppingToken = default
    )
    {
        // No joins in a find: load the memberships, then the roles.
        List<UserRoleEntity> memberships = await context
            .UserRoles.Find(userRole => userRole.UserId == userId)
            .ToListAsync(stoppingToken);

        if (memberships.Count == 0)
            return [];

        HashSet<Guid> roleIds = [.. memberships.Select(membership => membership.RoleId)];
        return await context
            .Roles.Find(role => roleIds.Contains(role.Id))
            .ToListAsync(stoppingToken);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<UserClaimEntity>> ListClaimsAsync(
        Guid userId,
        CancellationToken stoppingToken = default
    ) => await context.UserClaims.Find(claim => claim.UserId == userId).ToListAsync(stoppingToken);

    /// <inheritdoc />
    public Task AddToRoleAsync(Guid userId, Guid roleId, CancellationToken stoppingToken = default)
    {
        ChangeTracker.Stage(
            typeof(UserRoleEntity),
            (session, token) =>
                context.UserRoles.InsertOneWithSessionAsync(
                    session,
                    new UserRoleEntity { UserId = userId, RoleId = roleId },
                    token
                )
        );

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task RemoveFromRoleAsync(
        Guid userId,
        Guid roleId,
        CancellationToken stoppingToken = default
    )
    {
        ChangeTracker.Stage(
            typeof(UserRoleEntity),
            (session, token) =>
                context.UserRoles.DeleteOneWithSessionAsync(
                    session,
                    userRole => userRole.UserId == userId && userRole.RoleId == roleId,
                    token
                )
        );

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task AddClaimsAsync(
        Guid userId,
        IEnumerable<(string ClaimType, string ClaimValue)> claims,
        CancellationToken stoppingToken = default
    )
    {
        ChangeTracker.Stage(
            typeof(UserClaimEntity),
            (session, token) =>
                context.UserClaims.InsertManyWithSessionAsync(
                    session,
                    claims.Select(claim => new UserClaimEntity
                    {
                        Id = Guid.NewGuid(),
                        UserId = userId,
                        ClaimType = claim.ClaimType,
                        ClaimValue = claim.ClaimValue,
                    }),
                    token
                )
        );

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task RemoveClaimsAsync(
        Guid userId,
        IEnumerable<(string ClaimType, string ClaimValue)> claims,
        CancellationToken stoppingToken = default
    )
    {
        // Materialize the requested pairs now so the staged delegate does not capture a lazy
        // enumerable.
        (string ClaimType, string ClaimValue)[] requested = [.. claims];

        ChangeTracker.Stage(
            typeof(UserClaimEntity),
            (session, token) =>
                context.UserClaims.DeleteManyWithSessionAsync(
                    session,
                    claim =>
                        claim.UserId == userId
                        && requested.Any(r =>
                            r.ClaimType == claim.ClaimType && r.ClaimValue == claim.ClaimValue
                        ),
                    token
                )
        );

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task ReplaceClaimAsync(
        Guid userId,
        string currentClaimType,
        string currentClaimValue,
        string newClaimType,
        string newClaimValue,
        CancellationToken stoppingToken = default
    )
    {
        ChangeTracker.Stage(
            typeof(UserClaimEntity),
            (session, token) =>
                context.UserClaims.UpdateManyWithSessionAsync(
                    session,
                    claim =>
                        claim.UserId == userId
                        && claim.ClaimType == currentClaimType
                        && claim.ClaimValue == currentClaimValue,
                    Builders<UserClaimEntity>
                        .Update.Set(claim => claim.ClaimType, newClaimType)
                        .Set(claim => claim.ClaimValue, newClaimValue),
                    token
                )
        );

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<UserEntity>> ListByClaimAsync(
        string claimType,
        string claimValue,
        CancellationToken stoppingToken = default
    )
    {
        // No joins in a find: load the matching claims, then the users.
        List<UserClaimEntity> matches = await context
            .UserClaims.Find(claim =>
                claim.ClaimType == claimType && claim.ClaimValue == claimValue
            )
            .ToListAsync(stoppingToken);

        if (matches.Count == 0)
            return [];

        HashSet<Guid> userIds = [.. matches.Select(claim => claim.UserId)];
        return await Collection.Find(user => userIds.Contains(user.Id)).ToListAsync(stoppingToken);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<UserEntity>> SearchAsync(
        int skip,
        int take,
        CancellationToken stoppingToken = default
    ) =>
        await Collection
            .Find(FilterDefinition<UserEntity>.Empty)
            .SortBy(user => user.UserName)
            .Skip(skip)
            .Limit(take)
            .ToListAsync(stoppingToken);

    /// <inheritdoc />
    public async Task<int> CountAsync(CancellationToken stoppingToken = default) =>
        (int)
            await Collection.CountDocumentsAsync(
                FilterDefinition<UserEntity>.Empty,
                cancellationToken: stoppingToken
            );
}
