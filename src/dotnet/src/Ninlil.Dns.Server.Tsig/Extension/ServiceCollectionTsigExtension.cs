using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Ninlil.Dns.Server.Core.Resolution;
using Ninlil.Dns.Server.Tsig.Gss;
using Ninlil.Dns.Server.Tsig.Options;

// Define our namespace.
namespace Ninlil.Dns.Server.Tsig.Extension;

/// <summary>
///     This class provides the <see cref="IServiceCollection" /> extension that registers the
///     TSIG engine (<see cref="ITsigService" />) and its options.
/// </summary>
public static class ServiceCollectionTsigExtension
{
    /// <summary>
    ///     This method registers <see cref="ITsigService" /> (singleton),
    ///     <see cref="TsigSecretProtector" />, <see cref="TsigKeyLookupCache" /> (singleton),
    ///     <see cref="TimeProvider.System" /> (if no clock is registered),
    ///     <see cref="IDnsTransactionSignatureService" /> (singleton) and
    ///     <see cref="TsigServiceOptions" />. The caller
    ///     must also register an
    ///     <see cref="Ninlil.Dns.Data.Abstractions.Repository.ITsigKeyRepository" />
    ///     implementation and an
    ///     <see cref="Ninlil.Dns.Data.Abstractions.Repository.IEntityChangeNotifier" />, which
    ///     <see cref="TsigKeyLookupCache" /> uses to learn of key changes.
    /// </summary>
    /// <param name="instance">The current <see cref="IServiceCollection" /> instance.</param>
    /// <param name="configuration">The application configuration to read TSIG settings from.</param>
    /// <returns>The modified <paramref name="instance" /> of <see cref="IServiceCollection" />.</returns>
    public static IServiceCollection AddNinlilDnsServerTsig(
        this IServiceCollection instance,
        IConfiguration configuration
    )
    {
        // Data Protection encrypts TSIG shared secrets at rest (see TsigSecretProtector).
        instance.AddDataProtection();

        instance.Configure<TsigServiceOptions>(
            configuration.GetSection(TsigServiceOptions.SectionName)
        );

        instance.AddSingleton<TsigSecretProtector>();
        instance.TryAddSingleton(TimeProvider.System);
        instance.AddSingleton<TsigKeyLookupCache>();
        instance.AddSingleton<ITsigService, TsigService>();

        TsigServiceOptions.GssOptions gss =
            configuration
                .GetSection($"{TsigServiceOptions.SectionName}:Gss")
                .Get<TsigServiceOptions.GssOptions>()
            ?? new();
        if (gss.Enable)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(gss.MaxContexts);
            instance.TryAddSingleton<IGssSecurityContextFactory>(_ =>
            {
                if (!OperatingSystem.IsLinux())
                    throw new PlatformNotSupportedException(
                        "GSS-TSIG requires MIT Kerberos on Linux."
                    );
                if (
                    string.IsNullOrWhiteSpace(gss.KeytabPath)
                    || !Path.IsPathFullyQualified(gss.KeytabPath)
                    || !File.Exists(gss.KeytabPath)
                )
                    throw new InvalidOperationException(
                        "DnsServer:Tsig:Gss:KeytabPath must be an absolute path to an existing service keytab."
                    );
                if (
                    string.IsNullOrWhiteSpace(gss.ServicePrincipalName)
                    || !gss.ServicePrincipalName.StartsWith("DNS/", StringComparison.Ordinal)
                    || gss.ServicePrincipalName.IndexOf('@') <= 4
                    || gss.ServicePrincipalName.EndsWith('@')
                )
                    throw new InvalidOperationException(
                        "DnsServer:Tsig:Gss:ServicePrincipalName must include the DNS host and realm."
                    );
                return new MitGssSecurityContextFactory(gss.KeytabPath, gss.ServicePrincipalName);
            });
            instance.AddSingleton(services => new GssContextStore(
                services.GetRequiredService<IGssSecurityContextFactory>(),
                services.GetRequiredService<TimeProvider>(),
                gss.MaxContexts,
                services.GetRequiredService<ILogger<GssContextStore>>()
            ));
            instance.AddSingleton<IDnsQueryResolver, GssTkeyQueryResolver>();
        }

        // The query pipeline verifies signed requests and signs their replies through this.
        instance.AddSingleton<IDnsTransactionSignatureService, TsigTransactionSignatureService>();

        return instance;
    }
}
