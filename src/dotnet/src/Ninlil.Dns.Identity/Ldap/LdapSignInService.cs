using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using Ninlil.Dns.Common.Exceptions;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Identity.Authentication;
using Ninlil.Dns.Identity.Options;
using Ninlil.Dns.Identity.Token;

// Define our namespace.
namespace Ninlil.Dns.Identity.Ldap;

/// <summary>Publishes a committed LDAP account or role change to the host's account event stream.</summary>
public interface ILdapAccountChangeNotifier
{
    /// <summary>Signals that cluster peers can read the account and its current roles.</summary>
    void Changed(Guid userId);
}

/// <summary>
///     Matches a verified directory entry to its Ninlil account and updates role memberships
///     from the directory's direct groups. The login controller continues with normal MFA and
///     token issuance only when the account has at least one mapped role.
/// </summary>
public sealed class LdapSignInService(
    IOptionsMonitor<LdapOptions> options,
    ILdapDirectoryClient directory,
    IUserRepository users,
    IRoleRepository roles,
    IUnitOfWork unitOfWork,
    IJwtTokenService tokens,
    IAccessTokenRevalidator revalidator,
    ILdapAccountChangeNotifier changes,
    IUnitOfWorkTransactionFactory transactions = null
)
{
    /// <summary>External provider stored on accounts created through directory sign-in.</summary>
    public const string ProviderName = "Ldap";

    // Concurrent sign-ins on this node can observe the same first login or role change.
    // Fixed stripes bound process memory and keep unrelated directory binds concurrent.
    private static long completedBinds;
    private static readonly AccountLock[] AccountLocks = Enumerable
        .Range(0, 64)
        .Select(_ => new AccountLock())
        .ToArray();

    /// <summary>Binds the submitted credentials and returns the current account, or null on refusal.</summary>
    public async Task<UserEntity> AuthenticateAsync(
        string userName,
        string password,
        CancellationToken stoppingToken
    )
    {
        LdapOptions settings = options.CurrentValue;
        if (string.IsNullOrEmpty(password) || !settings.TryGetUserDn(userName, out _))
            return null;

        long beforeBind = Volatile.Read(ref completedBinds);
        LdapDirectoryEntry entry = await directory.BindAsync(
            settings,
            userName,
            password,
            stoppingToken
        );
        if (entry is null || entry.ObjectId == Guid.Empty || entry.Groups is null)
            return null;

        string subject = Subject(settings, entry.ObjectId);
        AccountLock account = AccountLocks[
            (uint)subject.GetHashCode(StringComparison.Ordinal) % (uint)AccountLocks.Length
        ];
        await account.Gate.WaitAsync(stoppingToken);
        try
        {
            if (!ReferenceEquals(options.CurrentValue, settings))
                return null;

            // The immutable ID is available only after the bind. If a competing bind for
            // this stripe completed meanwhile, refresh the snapshot while holding the lock.
            // This also serializes role decisions when multiple names bind to one entry.
            if (account.LastCompleted > beforeBind)
            {
                Guid expectedId = entry.ObjectId;
                entry = await directory.BindAsync(settings, userName, password, stoppingToken);
                if (
                    entry is null
                    || entry.ObjectId != expectedId
                    || entry.Groups is null
                    || !ReferenceEquals(options.CurrentValue, settings)
                )
                    return null;
            }
            return await ReconcileAsync(settings, entry, userName, subject, stoppingToken);
        }
        finally
        {
            account.LastCompleted = Interlocked.Increment(ref completedBinds);
            account.Gate.Release();
        }
    }

    private async Task<UserEntity> ReconcileAsync(
        LdapOptions settings,
        LdapDirectoryEntry entry,
        string userName,
        string subject,
        CancellationToken stoppingToken
    )
    {
        UserEntity user = await users.FindByExternalSubjectAsync(
            ProviderName,
            subject,
            stoppingToken
        );
        DateTimeOffset now = DateTimeOffset.UtcNow;
        if (user is not null && IsBlocked(user, now))
            return null;

        HashSet<string> groups = new(entry.Groups, StringComparer.OrdinalIgnoreCase);
        Guid[] candidates = settings
            .GroupMappings.Where(mapping => groups.Contains(mapping[37..]))
            .Select(mapping => Guid.ParseExact(mapping[..36], "D"))
            .Distinct()
            .ToArray();
        IReadOnlyList<Guid> desired =
            candidates.Length == 0
                ? []
                : await roles.ListIdsAsync(role => candidates.Contains(role.Id), stoppingToken);
        bool created = user is null;
        if (created)
        {
            if (desired.Count == 0)
                return null;
            user = CreateAccount(subject, userName, now);
            // A local administrator can already have chosen the generated username. Owning
            // that name never establishes that the local account is this directory identity.
            if (
                await users.FindByNormalizedUserNameAsync(user.NormalizedUserName, stoppingToken)
                    is not null
                || await users.FindByNormalizedEmailAsync(user.NormalizedEmail, stoppingToken)
                    is not null
            )
                return null;
        }

        HashSet<Guid> current = created
            ? []
            : [.. (await users.ListRolesAsync(user.Id, stoppingToken)).Select(role => role.Id)];
        if (!ReferenceEquals(options.CurrentValue, settings))
            return null;
        if (!created && current.SetEquals(desired))
            return desired.Count == 0 ? null : user;

        string newStamp = created ? user.SecurityStamp : Guid.NewGuid().ToString("N");
        await using IUnitOfWorkTransaction transaction = transactions is null
            ? null
            : await transactions.BeginAsync(stoppingToken);
        try
        {
            if (!ReferenceEquals(options.CurrentValue, settings))
                return null;
            // Guard the original stamp before changing memberships. Updating just the stamp
            // and cluster revision preserves concurrent administrator profile edits.
            if (created)
                await users.AddAsync(user, stoppingToken);
            else
                await users.RotateExternalSecurityStampAsync(user, newStamp, now, stoppingToken);
            foreach (Guid id in current.Except(desired))
                await users.RemoveFromRoleAsync(user.Id, id, stoppingToken);
            foreach (Guid id in desired.Except(current))
                await users.AddToRoleAsync(user.Id, id, stoppingToken);
            if (!created)
                await tokens.RevokeAllRefreshTokensAsync(user.Id, stoppingToken);
            await unitOfWork.SaveChangesAsync(stoppingToken);
            if (transaction is not null)
                await transaction.CommitAsync(stoppingToken);
        }
        catch (ConflictException)
        {
            // A concurrent account or membership change requires a fresh login decision.
            return null;
        }
        finally
        {
            revalidator.Invalidate();
        }
        changes.Changed(user.Id);
        if (desired.Count == 0 || !ReferenceEquals(options.CurrentValue, settings))
            return null;
        if (created)
            return user;

        // MongoDB does not track the user from the first read. Load the committed account
        // for MFA and token issuance. EF reloads its tracked entity inside the transaction.
        UserEntity saved = await users.FindByExternalSubjectAsync(
            ProviderName,
            subject,
            stoppingToken
        );
        return
            saved is not null
            && saved.SecurityStamp == newStamp
            && !IsBlocked(saved, DateTimeOffset.UtcNow)
            ? saved
            : null;
    }

    /// <summary>Orders sign-in decisions for a bounded subset of external subjects on this node.</summary>
    private sealed class AccountLock
    {
        public SemaphoreSlim Gate { get; } = new(1, 1);
        public long LastCompleted { get; set; }
    }

    private static bool IsBlocked(UserEntity user, DateTimeOffset now) =>
        user.IsDisabled || (user.LockoutEnabled && user.LockoutEndUtc > now);

    private static string Subject(LdapOptions settings, Guid objectId)
    {
        string host = IPAddress.TryParse(settings.Host, out IPAddress address)
            ? address.ToString()
            : new IdnMapping().GetAscii(settings.Host.TrimEnd('.')).ToLowerInvariant();
        // A fixed-width digest fits the existing external subject column even with a 253-byte host.
        string identity = FormattableString.Invariant(
            $"ldap\n{host}\n{settings.Port}\n{objectId:D}"
        );
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
    }

    private static UserEntity CreateAccount(string subject, string displayName, DateTimeOffset now)
    {
        string name = $"ldap-{subject}";
        // ASP.NET Identity requires a unique email for profile updates. The directory's bind
        // does not verify an email address, so use an undeliverable, unconfirmed placeholder.
        string email = $"{subject}@ldap.invalid";
        return new UserEntity
        {
            Id = Guid.NewGuid(),
            CreatedAtUtc = now,
            UserName = name,
            NormalizedUserName = name.ToUpperInvariant(),
            DisplayName = displayName,
            Email = email,
            NormalizedEmail = email.ToUpperInvariant(),
            EmailConfirmed = false,
            SecurityStamp = Guid.NewGuid().ToString("N"),
            ConcurrencyStamp = Guid.NewGuid().ToString(),
            ExternalIdentityProvider = ProviderName,
            ExternalSubjectId = subject,
        };
    }
}
