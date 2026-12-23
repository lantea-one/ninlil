using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Configuration.Memory;
using Ninlil.Dns.Data.Abstractions.Exceptions;
using Ninlil.Dns.Protocol.DnsOverQuic;
using Ninlil.Dns.Protocol.DnsOverTls;
using Ninlil.Dns.Server.Acme;
using Ninlil.Dns.Server.ClientIdentity.Vendor;
using Ninlil.Dns.Server.Core.Certificates;
using Ninlil.Dns.Server.DnsCrypt;
using Ninlil.Dns.Server.Recursive;
using Ninlil.Web.Options;

// Define our namespace.
namespace Ninlil.Web.Startup;

/// <summary>
///     Selects a single data directory at startup for this host. Other hosts in the same
///     process can use their own directories without changing the application base directory.
/// </summary>
internal static class HostDataDirectory
{
    /// <summary>The standalone setting exposed as <c>NINLIL_DATA_DIRECTORY</c>.</summary>
    public const string ConfigurationKey = "DataDirectory";

    private const UnixFileMode OwnerOnly =
        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    /// <summary>
    ///     Creates the data directory before any key or certificate is generated. The default
    ///     installation owns its data folder. An operator-supplied path could be an existing
    ///     shared folder, so never change its permissions or put secrets in it if it is shared.
    /// </summary>
    /// <param name="configuration">Startup configuration after loading the runtime file.</param>
    /// <returns>The absolute path to use until the next restart.</returns>
    public static string Initialize(ConfigurationManager configuration)
    {
        string setting = configuration[ConfigurationKey];
        bool useDefault = string.IsNullOrWhiteSpace(setting);
        string directory = useDefault ? Path.Combine(AppContext.BaseDirectory, "data") : setting;
        if (
            !Path.IsPathFullyQualified(directory)
            || Path.GetDirectoryName(Path.GetFullPath(directory)) == null
        )
            throw new DatabaseStartupRefusedException(
                "Set NINLIL_DATA_DIRECTORY to the absolute path of a dedicated folder below the filesystem root."
            );

        directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        if (OperatingSystem.IsWindows())
            Directory.CreateDirectory(directory);
        else
        {
            Directory.CreateDirectory(directory, OwnerOnly);
            if (useDefault)
                File.SetUnixFileMode(directory, OwnerOnly);
            else if (File.GetUnixFileMode(directory) != OwnerOnly)
                throw new DatabaseStartupRefusedException(
                    $"NINLIL_DATA_DIRECTORY '{directory}' must be private. Use a dedicated directory with mode 0700."
                );
        }

        if (!useDefault)
        {
            // A path saved by the operator must win, even after a settings reload. Placing
            // these defaults below the file providers also covers Kestrel's early binding.
            configuration.Sources.Insert(
                0,
                new MemoryConfigurationSource { InitialData = StateFileDefaults(directory) }
            );
        }
        return directory;
    }

    /// <summary>Relocates the default state files while retaining each component's file name.</summary>
    private static Dictionary<string, string> StateFileDefaults(string directory)
    {
        string Move(string path) => Path.Combine(directory, Path.GetFileName(path));
        string certificate = Move(new TlsCertificateOptions().SelfSignedCertificateStatePath);
        AcmeOptions acme = new();
        return new()
        {
            [$"{WebListenOptions.SectionName}:Certificate:SelfSignedCertificateStatePath"] =
                certificate,
            [$"{DnsOverTlsOptions.SectionName}:Certificate:SelfSignedCertificateStatePath"] =
                certificate,
            [$"{DnsOverQuicOptions.SectionName}:Certificate:SelfSignedCertificateStatePath"] =
                certificate,
            [$"{DnsCryptOptions.SectionName}:CertificateStateFilePath"] = Move(
                new DnsCryptOptions().CertificateStateFilePath
            ),
            [$"{RecursiveServerOptions.SectionName}:TrustAnchorStateFilePath"] = Move(
                new RecursiveServerOptions().TrustAnchorStateFilePath
            ),
            [$"{MacVendorLookupOptions.SectionName}:DataFilePath"] = Move(
                new MacVendorLookupOptions().DataFilePath
            ),
            [$"{AcmeOptions.SectionName}:AccountStateFilePath"] = Move(acme.AccountStateFilePath),
            [$"{AcmeOptions.SectionName}:CertificateDirectoryPath"] = Move(
                acme.CertificateDirectoryPath
            ),
        };
    }
}
