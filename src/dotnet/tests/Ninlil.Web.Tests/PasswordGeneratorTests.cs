using Microsoft.AspNetCore.Identity;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Web.Services;

// Define our namespace.
namespace Ninlil.Web.Tests;

/// <summary>
///     This class covers <see cref="PasswordGenerator" /> without a host. For a spread of password
///     policies up to the caps the identity settings accept (length 128, 64 unique characters),
///     many generated passwords must pass ASP.NET Core Identity's own
///     <see cref="PasswordValidator{TUser}" /> for that policy, so the generator and the policy
///     cannot drift apart.
/// </summary>
public class PasswordGeneratorTests
{
    private const int PasswordsPerPolicy = 200;

    /// <summary>
    ///     This type is a user store that does nothing. <see cref="UserManager{TUser}" /> needs a
    ///     store to be constructed; the password validator only reads the manager's options.
    /// </summary>
    private sealed class EmptyUserStore : IUserStore<UserEntity>
    {
        /// <summary>
        ///     Disposes no resources because the password validator fixture holds no persistent
        ///     store.
        /// </summary>
        public void Dispose() { }

        /// <summary>Supplies the model's identifier to Identity's validation path.</summary>
        public Task<string> GetUserIdAsync(UserEntity user, CancellationToken stoppingToken) =>
            Task.FromResult(user.Id.ToString());

        /// <summary>Uses the fixture model's username when Identity reads it.</summary>
        public Task<string> GetUserNameAsync(UserEntity user, CancellationToken stoppingToken) =>
            Task.FromResult(user.UserName);

        /// <summary>
        ///     Accepts a username assignment without mutating the validation-only fixture's model.
        /// </summary>
        public Task SetUserNameAsync(
            UserEntity user,
            string userName,
            CancellationToken stoppingToken
        ) => Task.CompletedTask;

        /// <summary>
        ///     Returns the model's username for normalized-name reads in the validation-only
        ///     fixture.
        /// </summary>
        public Task<string> GetNormalizedUserNameAsync(
            UserEntity user,
            CancellationToken stoppingToken
        ) => Task.FromResult(user.UserName);

        /// <summary>Accepts normalized-name writes without storing state in the fake.</summary>
        public Task SetNormalizedUserNameAsync(
            UserEntity user,
            string normalizedName,
            CancellationToken stoppingToken
        ) => Task.CompletedTask;

        /// <summary>
        ///     Returns success for create calls because this validator fixture stores no user rows.
        /// </summary>
        public Task<IdentityResult> CreateAsync(UserEntity user, CancellationToken stoppingToken) =>
            Task.FromResult(IdentityResult.Success);

        /// <summary>Returns success for update calls without touching storage.</summary>
        public Task<IdentityResult> UpdateAsync(UserEntity user, CancellationToken stoppingToken) =>
            Task.FromResult(IdentityResult.Success);

        /// <summary>Returns success for delete calls without touching storage.</summary>
        public Task<IdentityResult> DeleteAsync(UserEntity user, CancellationToken stoppingToken) =>
            Task.FromResult(IdentityResult.Success);

        /// <summary>
        ///     Reports no matching account for an identifier because the validator fixture stores
        ///     no users.
        /// </summary>
        public Task<UserEntity> FindByIdAsync(string userId, CancellationToken stoppingToken) =>
            Task.FromResult<UserEntity>(null);

        /// <summary>Reports no matching account for a normalized name.</summary>
        public Task<UserEntity> FindByNameAsync(
            string normalizedUserName,
            CancellationToken stoppingToken
        ) => Task.FromResult<UserEntity>(null);
    }

    private static PasswordOptions Policy(int length, int unique, bool requireAll = true) =>
        new()
        {
            RequiredLength = length,
            RequiredUniqueChars = unique,
            RequireDigit = requireAll,
            RequireLowercase = requireAll,
            RequireUppercase = requireAll,
            RequireNonAlphanumeric = requireAll,
        };

    private static async Task AssertPoliciesAcceptedAsync(PasswordOptions policy)
    {
        IdentityOptions identityOptions = new() { Password = policy };
        UserManager<UserEntity> manager = new(
            new EmptyUserStore(),
            Microsoft.Extensions.Options.Options.Create(identityOptions),
            null,
            null,
            null,
            null,
            null,
            null,
            null
        );
        PasswordValidator<UserEntity> validator = new();
        UserEntity user = new() { Id = Guid.NewGuid(), UserName = "someone" };

        for (int i = 0; i < PasswordsPerPolicy; i++)
        {
            string password = PasswordGenerator.GenerateStrongRandomPassword(policy);

            IdentityResult result = await validator.ValidateAsync(manager, user, password);

            Assert.True(
                result.Succeeded,
                $"Policy {policy.RequiredLength}/{policy.RequiredUniqueChars} rejected '{password}': "
                    + string.Join(", ", result.Errors.Select(e => e.Code))
            );
            Assert.True(password.Length >= policy.RequiredLength);
            Assert.True(password.Distinct().Count() >= policy.RequiredUniqueChars);
        }
    }

    /// <summary>
    ///     Checks generated length, character diversity and every required category through
    ///     Identity's configured validator.
    /// </summary>
    [Theory]
    [InlineData(1, 1)]
    [InlineData(12, 1)]
    [InlineData(12, 12)]
    [InlineData(24, 20)]
    [InlineData(24, 24)]
    [InlineData(25, 24)]
    [InlineData(40, 30)]
    [InlineData(64, 64)]
    [InlineData(100, 64)]
    [InlineData(128, 1)]
    [InlineData(128, 20)]
    [InlineData(128, 24)]
    [InlineData(128, 64)]
    public async Task GenerateStrongRandomPassword_ForAPolicyWithEveryClassRequired_PassesIdentityValidation(
        int length,
        int unique
    ) => await AssertPoliciesAcceptedAsync(Policy(length, unique));

    /// <summary>
    ///     Exercises the validator with policies that allow all character categories to be
    ///     optional.
    /// </summary>
    [Theory]
    [InlineData(6, 1)]
    [InlineData(30, 25)]
    [InlineData(128, 64)]
    public async Task GenerateStrongRandomPassword_ForAPolicyWithNoClassRequired_PassesIdentityValidation(
        int length,
        int unique
    ) => await AssertPoliciesAcceptedAsync(Policy(length, unique, requireAll: false));

    /// <summary>
    ///     Checks the built-in fallback policy and generated minimum length when no policy is
    ///     supplied.
    /// </summary>
    [Fact]
    public async Task GenerateStrongRandomPassword_WithoutAPolicy_PassesTheDefaultPolicy()
    {
        string password = PasswordGenerator.GenerateStrongRandomPassword();

        Assert.Equal(PasswordGenerator.MinimumGeneratedLength, password.Length);
        await AssertPoliciesAcceptedAsync(new PasswordOptions());
    }

    /// <summary>Checks that successive generated values differ under the same policy.</summary>
    [Fact]
    public void GenerateStrongRandomPassword_TwiceInARow_ReturnsDifferentPasswords() =>
        Assert.NotEqual(
            PasswordGenerator.GenerateStrongRandomPassword(),
            PasswordGenerator.GenerateStrongRandomPassword()
        );
}
