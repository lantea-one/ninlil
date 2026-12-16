using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Ninlil.Dns.Common.Net;
using Ninlil.Dns.Identity.Options;
using Ninlil.Dns.Identity.RateLimiting;

// Define our namespace.
namespace Ninlil.Dns.Identity.Extension;

/// <summary>
///     Registers the ASP.NET Core rate-limit policies for sign-in and account recovery. Each
///     client IPv4 address or IPv6 /64 has a local budget for each policy. When a shared counter
///     is registered, locally admitted attempts also count toward that policy's cluster budget.
/// </summary>
public static class ServiceCollectionAdminLoginRateLimitingExtension
{
    /// <summary>
    ///     The password sign-in, second-factor sign-in and e-mail code endpoints share this policy.
    /// </summary>
    public const string AuthenticationEndpointPolicyName = "admin-login";

    /// <summary>
    ///     This constant contains the policy name that
    ///     <c>Web.Controllers.AuthController.ForgotPassword</c> applies, so an anonymous caller
    ///     cannot make the server send unlimited reset e-mails. <c>AuthController.ResetPassword</c>
    ///     and <c>AuthController.ConfirmEmailChange</c> apply it too, so guessing a token is
    ///     limited. It uses the same <see cref="AdminLoginRateLimitOptions" /> limits as
    ///     <see cref="AuthenticationEndpointPolicyName" /> but counts separately, so asking for a reset link does not use up sign-in attempts.
    /// </summary>
    public const string PasswordResetEndpointPolicyName = "password-reset";

    /// <summary>
    ///     This method registers <see cref="AdminLoginRateLimitOptions" /> and the
    ///     <see cref="AuthenticationEndpointPolicyName" /> and
    ///     <see cref="PasswordResetEndpointPolicyName" /> policies: each a fixed-window limiter partitioned
    ///     by client IP address, or by the /64 network for an IPv6 client (see
    ///     <see cref="AdminLoginRateLimitOptions" /> for why not by user name), with <see cref="FixedWindowRateLimiterOptions.QueueLimit" /> zero, so a request over
    ///     the limit gets <c>429 Too Many Requests</c> at once rather than waiting in a queue.
    ///     <para>
    ///         <b>The policy is registered even when <see cref="AdminLoginRateLimitOptions.Enable" />
    ///         is <see langword="false" />.</b> The middleware throws at request time if
    ///         <c>[EnableRateLimiting(name)]</c> names an unregistered policy, so a disabled limiter
    ///         registers the same name backed by <see cref="RateLimitPartition.GetNoLimiter{TKey}" />,
    ///         a partition that never limits.
    ///     </para>
    /// </summary>
    /// <param name="instance">The current <see cref="IServiceCollection" /> instance.</param>
    /// <param name="configuration">The application configuration to read admin login rate limit settings from.</param>
    /// <returns>The modified <paramref name="instance" /> of <see cref="IServiceCollection" />.</returns>
    public static IServiceCollection AddNinlilDnsAdminLoginRateLimiting(
        this IServiceCollection instance,
        IConfiguration configuration
    )
    {
        instance.Configure<AdminLoginRateLimitOptions>(
            configuration.GetSection(AdminLoginRateLimitOptions.SectionName)
        );

        AdminLoginRateLimitOptions options =
            configuration
                .GetSection(AdminLoginRateLimitOptions.SectionName)
                .Get<AdminLoginRateLimitOptions>()
            ?? new AdminLoginRateLimitOptions();

        RateLimitWindowClock windowClock = new(options.Window);

        instance.AddRateLimiter();
        instance.AddOptions<RateLimiterOptions>().Configure<IServiceProvider>(ConfigurePolicies);
        return instance;

        void ConfigurePolicies(RateLimiterOptions rateLimiterOptions, IServiceProvider services)
        {
            IAdminLoginAttemptCounter counter = services.GetService<IAdminLoginAttemptCounter>();
            TimeProvider clock = services.GetService<TimeProvider>() ?? TimeProvider.System;

            // Set explicitly so a change in the library default cannot alter the response.
            rateLimiterOptions.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

            // Use the deadline of the budget that denied the request. RFC 9110 §10.2.3
            // requires an integer number of seconds, rounded up to avoid an early retry.
            rateLimiterOptions.OnRejected = (context, _) =>
            {
                string policyName = context
                    .HttpContext.GetEndpoint()
                    ?.Metadata.GetMetadata<EnableRateLimitingAttribute>()
                    ?.PolicyName;

                TimeSpan? retryAfter = null;
                if (
                    context.Lease is SharedLimitLease
                    && context.Lease.TryGetMetadata(
                        MetadataName.RetryAfter,
                        out TimeSpan sharedRemaining
                    )
                )
                    retryAfter = sharedRemaining;
                else if (policyName is not null)
                    retryAfter = windowClock.Remaining(
                        policyName,
                        GetPartitionKey(context.HttpContext.Connection.RemoteIpAddress)
                    );

                if (
                    retryAfter is null
                    && context.Lease.TryGetMetadata(MetadataName.RetryAfter, out TimeSpan reported)
                )
                    retryAfter = reported;

                if (retryAfter is not null)
                    context.HttpContext.Response.Headers.RetryAfter = Math.Max(
                            1,
                            (long)Math.Ceiling(retryAfter.Value.TotalSeconds)
                        )
                        .ToString(CultureInfo.InvariantCulture);

                return ValueTask.CompletedTask;
            };

            // Each policy keeps its own partitions, so the two counters are independent.
            rateLimiterOptions.AddPolicy(
                AuthenticationEndpointPolicyName,
                httpContext =>
                    GetPartition(AuthenticationEndpointPolicyName, httpContext, counter, clock)
            );
            rateLimiterOptions.AddPolicy(
                PasswordResetEndpointPolicyName,
                httpContext =>
                    GetPartition(PasswordResetEndpointPolicyName, httpContext, counter, clock)
            );
        }

        // Partitioned by client network, never by user name, so an attacker cannot lock a known
        // administrator out. An IPv4 client (including one on a dual-stack socket) is keyed by
        // its plain IPv4 address. An IPv6 client is keyed by its /64, the smallest network a
        // provider normally assigns to one subscriber, because an attacker holding a /64 can
        // otherwise rotate through 2^64 addresses and never meet the limit. Connections without
        // a remote address share one "unknown" partition.
        static string GetPartitionKey(IPAddress remoteAddress)
        {
            IPAddress address = ClientAddress.Normalize(remoteAddress);

            if (address is null)
                return "unknown";

            if (address.AddressFamily != AddressFamily.InterNetworkV6)
                return address.ToString();

            byte[] network = address.GetAddressBytes();
            Array.Clear(network, 8, 8);
            return $"{new IPAddress(network)}/64";
        }

        RateLimitPartition<string> GetPartition(
            string policyName,
            HttpContext httpContext,
            IAdminLoginAttemptCounter counter,
            TimeProvider clock
        )
        {
            string partitionKey = GetPartitionKey(httpContext.Connection.RemoteIpAddress);
            if (!options.Enable)
                return RateLimitPartition.GetNoLimiter(partitionKey);

            FixedWindowRateLimiterOptions CreateOptions(string network)
            {
                windowClock.WindowStarted(policyName, network);
                return new FixedWindowRateLimiterOptions
                {
                    PermitLimit = options.PermitLimit,
                    Window = options.Window,
                    QueueLimit = 0,
                    QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                    // The partitioned limiter replenishes active partitions with its shared timer.
                    AutoReplenishment = false,
                };
            }

            return counter is null
                ? RateLimitPartition.GetFixedWindowLimiter(partitionKey, CreateOptions)
                : RateLimitPartition.Get(
                    partitionKey,
                    network => new SharedAdminLoginRateLimiter(
                        CreateOptions(network),
                        counter,
                        clock,
                        policyName,
                        network
                    )
                );
        }
    }
}
