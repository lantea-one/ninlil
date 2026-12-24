using Microsoft.EntityFrameworkCore;
using Ninlil.Dns.Common.Exceptions;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;

// Define our namespace.
namespace Ninlil.Dns.Data.EntityFrameworkCore.Repository;

/// <summary>
///     This class implements <see cref="IUserRepository" /> against
///     <see cref="NinlilDnsContext" />.
/// </summary>
/// <param name="context">The database context to operate against.</param>
public class UserRepository(NinlilDnsContext context)
    : EntityFrameworkRepositoryBase<UserEntity>(context),
        IUserRepository
{
    /// <inheritdoc />
    public override async Task AddAsync(UserEntity user, CancellationToken stoppingToken = default)
    {
        user.TakeZoneGrantChange();
        await base.AddAsync(user, stoppingToken);
    }

    /// <inheritdoc />
    public override void Update(UserEntity user)
    {
        bool replaceGrants = user.TakeZoneGrantChange();
        base.Update(user);

        // Identity also writes the user for profile and sign-in changes. A stale account
        // snapshot must not overwrite a grant written by another request.
        var account = Context.Entry(user);
        account.Property(row => row.AllowedZoneIds).IsModified = replaceGrants;
        account.Property(row => row.ZoneGrantVersion).IsModified = replaceGrants;
    }

    /// <inheritdoc />
    public async Task<(long Version, Guid[] Ids)?> ReadZoneGrantsAsync(
        Guid id,
        CancellationToken stoppingToken = default
    )
    {
        var policy = await Set.Where(user => user.Id == id)
            .Select(user => new { user.ZoneGrantVersion, user.AllowedZoneIds })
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
        Context.EnsureWritable("Applying user zone grants");
        ArgumentOutOfRangeException.ThrowIfLessThan(version, expectedVersion);

        // The array conversion compares the serialized column value. Comparing both fields
        // prevents another peer's edit with the same revision from being silently replaced.
        return await Set.Where(user =>
                    user.Id == id
                    && user.ZoneGrantVersion == expectedVersion
                    && user.AllowedZoneIds == expectedIds
                )
                .ExecuteUpdateAsync(
                    setters =>
                        setters
                            .SetProperty(user => user.AllowedZoneIds, ids)
                            .SetProperty(user => user.ZoneGrantVersion, version),
                    stoppingToken
                ) == 1;
    }

    /// <inheritdoc />
    public Task<UserEntity> FindByNormalizedUserNameAsync(
        string normalizedUserName,
        CancellationToken stoppingToken = default
    ) =>
        Set.FirstOrDefaultAsync(
            user => user.NormalizedUserName == normalizedUserName,
            stoppingToken
        );

    /// <inheritdoc />
    public Task<UserEntity> FindByNormalizedEmailAsync(
        string normalizedEmail,
        CancellationToken stoppingToken = default
    ) => Set.FirstOrDefaultAsync(user => user.NormalizedEmail == normalizedEmail, stoppingToken);

    /// <inheritdoc />
    public Task<UserEntity> FindByExternalSubjectAsync(
        string provider,
        string subjectId,
        CancellationToken stoppingToken = default
    ) =>
        Set.FirstOrDefaultAsync(
            user =>
                user.ExternalIdentityProvider == provider && user.ExternalSubjectId == subjectId,
            stoppingToken
        );

    /// <inheritdoc />
    public async Task RotateExternalSecurityStampAsync(
        UserEntity user,
        string newStamp,
        DateTimeOffset modifiedAtUtc,
        CancellationToken stoppingToken = default
    )
    {
        Context.EnsureWritable("Updating external account roles");
        if (Context.Database.CurrentTransaction is null)
            throw new InvalidOperationException(
                "External role changes require a database transaction."
            );
        int matched = await Set.Where(row =>
                row.Id == user.Id
                && row.ExternalIdentityProvider == user.ExternalIdentityProvider
                && row.ExternalSubjectId == user.ExternalSubjectId
                && row.SecurityStamp == user.SecurityStamp
                && !row.IsDisabled
            )
            .ExecuteUpdateAsync(
                setters =>
                    setters
                        .SetProperty(row => row.SecurityStamp, newStamp)
                        .SetProperty(row => row.UpdatedAtUtc, modifiedAtUtc)
                        .SetProperty(row => row.OriginatingNodeId, (Guid?)null),
                stoppingToken
            );
        if (matched == 0)
            throw new ConflictException("The account changed during directory sign-in.");
        // The login controller and token issuer use this scoped context for subsequent reads.
        await Context.Entry(user).ReloadAsync(stoppingToken);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<RoleEntity>> ListRolesAsync(
        Guid userId,
        CancellationToken stoppingToken = default
    ) =>
        await (
            from userRole in Context.UserRoles
            join role in Context.Roles on userRole.RoleId equals role.Id
            where userRole.UserId == userId
            select role
        ).ToListAsync(stoppingToken);

    /// <inheritdoc />
    public async Task<IReadOnlyList<UserClaimEntity>> ListClaimsAsync(
        Guid userId,
        CancellationToken stoppingToken = default
    ) => await Context.UserClaims.Where(claim => claim.UserId == userId).ToListAsync(stoppingToken);

    /// <inheritdoc />
    public async Task AddToRoleAsync(
        Guid userId,
        Guid roleId,
        CancellationToken stoppingToken = default
    ) =>
        await Context.UserRoles.AddAsync(
            new UserRoleEntity { UserId = userId, RoleId = roleId },
            stoppingToken
        );

    /// <inheritdoc />
    public async Task RemoveFromRoleAsync(
        Guid userId,
        Guid roleId,
        CancellationToken stoppingToken = default
    )
    {
        UserRoleEntity membership = await Context.UserRoles.FirstOrDefaultAsync(
            userRole => userRole.UserId == userId && userRole.RoleId == roleId,
            stoppingToken
        );

        if (membership is null)
            return;

        Context.UserRoles.Remove(membership);
    }

    /// <inheritdoc />
    public async Task AddClaimsAsync(
        Guid userId,
        IEnumerable<(string ClaimType, string ClaimValue)> claims,
        CancellationToken stoppingToken = default
    ) =>
        await Context.UserClaims.AddRangeAsync(
            claims.Select(claim => new UserClaimEntity
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                ClaimType = claim.ClaimType,
                ClaimValue = claim.ClaimValue,
            }),
            stoppingToken
        );

    /// <inheritdoc />
    public async Task RemoveClaimsAsync(
        Guid userId,
        IEnumerable<(string ClaimType, string ClaimValue)> claims,
        CancellationToken stoppingToken = default
    )
    {
        // Materialize the requested pairs once so the filter below does not re-enumerate them.
        (string ClaimType, string ClaimValue)[] requested = [.. claims];

        // Load the user's claims and match the pairs in memory, since a tuple list does not
        // translate to SQL.
        List<UserClaimEntity> matches = await Context
            .UserClaims.Where(claim => claim.UserId == userId)
            .ToListAsync(stoppingToken);

        Context.UserClaims.RemoveRange(
            matches.Where(claim =>
                requested.Any(r =>
                    r.ClaimType == claim.ClaimType && r.ClaimValue == claim.ClaimValue
                )
            )
        );
    }

    /// <inheritdoc />
    public async Task ReplaceClaimAsync(
        Guid userId,
        string currentClaimType,
        string currentClaimValue,
        string newClaimType,
        string newClaimValue,
        CancellationToken stoppingToken = default
    )
    {
        List<UserClaimEntity> matches = await Context
            .UserClaims.Where(claim =>
                claim.UserId == userId
                && claim.ClaimType == currentClaimType
                && claim.ClaimValue == currentClaimValue
            )
            .ToListAsync(stoppingToken);

        foreach (UserClaimEntity claim in matches)
        {
            claim.ClaimType = newClaimType;
            claim.ClaimValue = newClaimValue;
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<UserEntity>> ListByClaimAsync(
        string claimType,
        string claimValue,
        CancellationToken stoppingToken = default
    ) =>
        await (
            from claim in Context.UserClaims
            join user in Set on claim.UserId equals user.Id
            where claim.ClaimType == claimType && claim.ClaimValue == claimValue
            select user
        ).ToListAsync(stoppingToken);

    /// <inheritdoc />
    public async Task<IReadOnlyList<UserEntity>> SearchAsync(
        int skip,
        int take,
        CancellationToken stoppingToken = default
    ) =>
        await Set.AsNoTracking()
            .OrderBy(user => user.UserName)
            .Skip(skip)
            .Take(take)
            .ToListAsync(stoppingToken);

    /// <inheritdoc />
    public async Task<int> CountAsync(CancellationToken stoppingToken = default) =>
        await Set.CountAsync(stoppingToken);
}
