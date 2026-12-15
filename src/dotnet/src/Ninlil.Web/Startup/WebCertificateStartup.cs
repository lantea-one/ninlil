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
        if (hasConfiguredPfx && !HasLocalPathSyntax(path))
            throw Refuse(options, includePath: false);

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
                && exception is CryptographicException or IOException or UnauthorizedAccessException
            )
        {
            throw Refuse(options, includePath: IsDisplayablePath(path, options.PfxPassword));
        }
    }

    private static DatabaseStartupRefusedException Refuse(
        TlsCertificateOptions options,
        bool includePath
    )
    {
        string location = includePath ? $" at '{options.PfxPath}'" : "";
        return new DatabaseStartupRefusedException(
            $"The web certificate{location} could not be loaded. "
                + "Check that NINLIL_DNS_SERVER_WEB_CERTIFICATE_PFX_PATH names a readable PFX file "
                + "and that NINLIL_DNS_SERVER_WEB_CERTIFICATE_PFX_PASSWORD matches it."
        );
    }

    private static bool IsDisplayablePath(string path, string password)
    {
        // A bare value without a file extension or root might be a password set in the
        // wrong field. Keep relative PFX names useful while leaving suspicious values out.
        if (
            path.IndexOfAny(['?', '#', '=', '<', '>', '|']) >= 0
            || path.StartsWith(@"\\", StringComparison.Ordinal)
            || path.StartsWith("//", StringComparison.Ordinal)
            || (
                !string.IsNullOrEmpty(password) && path.Contains(password, StringComparison.Ordinal)
            )
        )
            return false;

        string extension = Path.GetExtension(path);
        return Path.IsPathFullyQualified(path)
            || extension.Equals(".pfx", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".p12", StringComparison.OrdinalIgnoreCase);
    }

    private static bool HasLocalPathSyntax(string path)
    {
        // PKCS#12 is loaded from the filesystem. A URI can carry user info and a path with
        // line separators can forge log entries, even during a certificate store fallback.
        if (
            path.Contains("://", StringComparison.Ordinal)
            || HasUriScheme(path)
            || path.Any(character => char.IsControl(character) || character is '\u2028' or '\u2029')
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

    private static bool HasUriScheme(string path)
    {
        int colon = path.IndexOf(':');
        // A Windows drive path also starts with a letter and colon.
        return colon > 0
            && !(OperatingSystem.IsWindows() && colon == 1 && Path.IsPathFullyQualified(path))
            && Uri.CheckSchemeName(path[..colon]);
    }
}
