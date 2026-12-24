using System.Formats.Asn1;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Ninlil.Dns.Identity.Options;

// Define our namespace.
namespace Ninlil.Dns.Identity.Ldap;

/// <summary>Authenticates one console sign-in over a new TLS connection and reads the bound entry's identity and direct groups.</summary>
public sealed class LdapDirectoryClient : ILdapDirectoryClient
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(8);
    private readonly X509Certificate2 trustedRoot;

    /// <summary>Uses the host's trusted certificate authorities for the configured directory.</summary>
    public LdapDirectoryClient() { }

    internal LdapDirectoryClient(X509Certificate2 trustedRoot) => this.trustedRoot = trustedRoot;

    /// <inheritdoc />
    public async Task<LdapDirectoryEntry> BindAsync(
        LdapOptions options,
        string userName,
        string password,
        CancellationToken stoppingToken
    )
    {
        stoppingToken.ThrowIfCancellationRequested();
        // RFC 4513 §5.1.2 defines a bind with an empty password as unauthenticated.
        if (
            string.IsNullOrEmpty(password)
            || password.Length > 4096
            || options is null
            || !options.TryGetUserDn(userName, out string dn)
        )
            return null;

        using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(
            stoppingToken
        );
        deadline.CancelAfter(Timeout);
        try
        {
            using TcpClient client = new();
            await client.ConnectAsync(options.Host, options.Port, deadline.Token);
            await using SslStream tls = new(client.GetStream());
            // RFC 4513 §3.1.3 requires the directory's identity to match the TLS peer.
            SslClientAuthenticationOptions authentication = new() { TargetHost = options.Host };
            if (trustedRoot is not null)
                authentication.CertificateChainPolicy = new X509ChainPolicy
                {
                    TrustMode = X509ChainTrustMode.CustomRootTrust,
                    CustomTrustStore = { trustedRoot },
                    RevocationMode = X509RevocationMode.NoCheck,
                };
            await tls.AuthenticateAsClientAsync(authentication, deadline.Token);
            byte[] bind = LdapWire.BindRequest(dn, password);
            try
            {
                await tls.WriteAsync(bind, deadline.Token);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(bind);
            }

            LdapWire.ReadSuccess(await LdapWire.ReadMessageAsync(tls, 1, deadline.Token), 1);
            await tls.WriteAsync(LdapWire.SearchRequest(dn), deadline.Token);
            LdapDirectoryEntry entry = LdapWire.ReadEntry(
                await LdapWire.ReadMessageAsync(tls, 2, deadline.Token),
                dn
            );
            LdapWire.ReadSuccess(await LdapWire.ReadMessageAsync(tls, 2, deadline.Token), 5);
            return entry;
        }
        catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception exception)
            when (exception
                    is IOException
                        or SocketException
                        or AuthenticationException
                        or AsnContentException
                        or InvalidDataException
                        or ArgumentException
                        or CryptographicException
            )
        {
            stoppingToken.ThrowIfCancellationRequested();
            return null;
        }
    }
}
