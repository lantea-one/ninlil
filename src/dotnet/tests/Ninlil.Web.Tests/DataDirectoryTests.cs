using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Ninlil.Dns.Data.Abstractions.Options;
using Ninlil.Dns.Server.Backup.Options;

// Define our namespace.
namespace Ninlil.Web.Tests;

/// <summary>
///     These tests start another host to exercise the data directory setting before the host
///     creates its keys and node identity. The collection serializes process environment changes.
/// </summary>
[Collection(WebTestCollection.Name)]
public class DataDirectoryTests(NinlilDnsWebApplicationFactory factory)
{
    /// <summary>The persisted identity must match the id the running node advertises.</summary>
    [Fact]
    public void ConfiguredDirectory_ASecondHostWritesItsNodeIdThere()
    {
        const string variable = "NINLIL_DATA_DIRECTORY";
        string previous = Environment.GetEnvironmentVariable(variable);
        DirectoryInfo parent = Directory.CreateTempSubdirectory("ninlil-data-");
        string directory = Path.Combine(parent.FullName, "state");
        try
        {
            Environment.SetEnvironmentVariable(variable, directory);
            using WebApplicationFactory<Program> host = factory.CreateSecondHost(_ => { });
            string file = Path.Combine(directory, "cluster-node-id.txt");
            Assert.True(File.Exists(file), $"Missing node identity at {file}");
            string nodeId = File.ReadAllText(file).Trim();
            Assert.True(Guid.TryParse(nodeId, out _));
            IConfiguration configuration = host.Services.GetRequiredService<IConfiguration>();
            Assert.Equal(nodeId, configuration["Cluster:NodeId"]);
            Assert.Equal(
                directory,
                host.Services.GetRequiredService<BackupPathSettings>().DataProtectionKeyRingDirectory
            );
            Assert.Equal(
                Environment.GetEnvironmentVariable("NINLIL_STORAGE_CONNECTION_STRING"),
                host.Services.GetRequiredService<StorageOptions>().ConnectionString
            );
            Assert.Equal(
                Environment.GetEnvironmentVariable(
                    "NINLIL_DNS_SERVER_MAC_VENDOR_LOOKUP_DATA_FILE_PATH"
                ),
                configuration["DnsServer:MacVendorLookup:DataFilePath"]
            );
            string certificate = Path.Combine(directory, "protocol-tls-certificate.pfx");
            Assert.True(File.Exists(certificate));
            foreach (
                string section in new[] { "Web", "Protocol:DnsOverTls", "Protocol:DnsOverQuic" }
            )
                Assert.Equal(
                    certificate,
                    configuration[$"DnsServer:{section}:Certificate:SelfSignedCertificateStatePath"]
                );
            Assert.Equal(
                Path.Combine(directory, "dnscrypt-certificates.json"),
                configuration["DnsServer:Protocol:DnsCrypt:CertificateStateFilePath"]
            );
            Assert.Equal(
                Path.Combine(directory, "recursive-trust-anchors.json"),
                configuration["DnsServer:Recursive:TrustAnchorStateFilePath"]
            );
            Assert.Equal(
                Path.Combine(directory, "acme-account.json"),
                configuration["DnsServer:Acme:AccountStateFilePath"]
            );
            Assert.Equal(
                Path.Combine(directory, "acme-certificates"),
                configuration["DnsServer:Acme:CertificateDirectoryPath"]
            );
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, previous);
            TemporaryFiles.DeleteDirectory(parent.FullName);
        }
    }
}
