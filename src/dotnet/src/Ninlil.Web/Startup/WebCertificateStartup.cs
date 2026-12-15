using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using Ninlil.Dns.Data.Abstractions.Exceptions;
using Ninlil.Dns.Server.Core.Certificates;

// Define our namespace.
namespace Ninlil.Web.Startup;

/// <summary>
///     Creates Kestrel's certificate provider and translates failures loading a configured PFX to
///     a startup refusal with operator guidance and no provider exception or credentials.
/// </summary>
internal static class WebCertificateStartup
{
    /// <summary>
    ///     Creates the certificate provider used by the web listener, including certificate reloads.
    /// </summary>
    /// <param name="options">The web listener's certificate settings.</param>
    /// <param name="logger">The logger for certificate provider events.</param>
    /// <returns>The provider that supplies certificates to Kestrel.</returns>
    /// <exception cref="DatabaseStartupRefusedException">
    ///     The configured PFX path or password cannot be used.
    /// </exception>
    public static ReloadableTlsCertificateProvider Load(
        TlsCertificateOptions options,
        ILogger logger
    )
    {
        string path = options.PfxPath;
        bool hasConfiguredPfx = !string.IsNullOrWhiteSpace(path);

        try
        {
            return new ReloadableTlsCertificateProvider(
                options,
                logger,
                options.CertificateReloadPollInterval
            );
        }
        catch (Exception exception)
            when (hasConfiguredPfx
                && exception
                    is CryptographicException
                        or IOException
                        or UnauthorizedAccessException
                        or (ArgumentException and not ArgumentOutOfRangeException)
                        or (NotSupportedException and not PlatformNotSupportedException)
            )
        {
            string location = IsDisplayablePath(path, options.PfxPassword) ? $" at '{path}'" : "";
            throw new DatabaseStartupRefusedException(
                $"The web certificate{location} could not be loaded. "
                    + "Check that NINLIL_DNS_SERVER_WEB_CERTIFICATE_PFX_PATH names a readable PFX file "
                    + "and that NINLIL_DNS_SERVER_WEB_CERTIFICATE_PFX_PASSWORD matches it."
            );
        }
    }

    private static bool IsDisplayablePath(string path, string password)
    {
        // Keep the original path semantics for loading. Only report paths that look like
        // ordinary absolute local paths so a mistaken URI or bare credential stays private.
        if (
            !Path.IsPathFullyQualified(path)
            || path.StartsWith(@"\\", StringComparison.Ordinal)
            || path.StartsWith("//", StringComparison.Ordinal)
            || path.Contains("://", StringComparison.Ordinal)
            || path.IndexOfAny(['?', '#', '=', '<', '>', '|']) >= 0
            || path.Any(character => char.IsControl(character) || character is '\u2028' or '\u2029')
            || (
                !string.IsNullOrEmpty(password) && path.Contains(password, StringComparison.Ordinal)
            )
        )
            return false;

        try
        {
            _ = Path.GetFullPath(path);
            return true;
        }
        catch (Exception exception)
            when (exception is ArgumentException or IOException or NotSupportedException)
        {
            return false;
        }
    }
}
