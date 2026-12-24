using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Ninlil.Dns.Identity.Ldap;
using Ninlil.Dns.Identity.Options;

// Define our namespace.
namespace Ninlil.Dns.Identity.Tests;

/// <summary>Exercises the LDAP console client against an ephemeral TLS listener and independently encoded bind and base-search messages.</summary>
public sealed class LdapDirectoryClientTests : IDisposable
{
    private const string Dn = "uid=kai,ou=people,dc=example,dc=test";
    private const string Group = "cn=operators,dc=example,dc=test";
    private static readonly Guid Id = Guid.Parse("12345678-4321-4abc-8def-abcdef123456");
    private readonly X509Certificate2 root;
    private readonly X509Certificate2 leaf;

    /// <summary>Creates a private CA and a loopback-only server certificate for this test.</summary>
    public LdapDirectoryClientTests()
    {
        using RSA caKey = RSA.Create(2048);
        CertificateRequest authority = new(
            "CN=LDAP directory test root",
            caKey,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1
        );
        authority.CertificateExtensions.Add(
            new X509BasicConstraintsExtension(true, false, 0, true)
        );
        authority.CertificateExtensions.Add(
            new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true)
        );
        root = authority.CreateSelfSigned(
            DateTimeOffset.UtcNow.AddHours(-1),
            DateTimeOffset.UtcNow.AddDays(1)
        );
        using RSA serverKey = RSA.Create(2048);
        CertificateRequest server = new(
            "CN=localhost",
            serverKey,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1
        );
        SubjectAlternativeNameBuilder names = new();
        names.AddDnsName("localhost");
        server.CertificateExtensions.Add(names.Build());
        server.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        server.CertificateExtensions.Add(
            new X509EnhancedKeyUsageExtension(new OidCollection { new("1.3.6.1.5.5.7.3.1") }, false)
        );
        using X509Certificate2 issued = server.Create(
            root,
            DateTimeOffset.UtcNow.AddMinutes(-5),
            DateTimeOffset.UtcNow.AddHours(1),
            RandomNumberGenerator.GetBytes(16)
        );
        // Windows Schannel needs a key container for server authentication. Import
        // the test leaf with its key and leave the machine trust store untouched.
        using X509Certificate2 ephemeral = issued.CopyWithPrivateKey(serverKey);
        leaf = X509CertificateLoader.LoadPkcs12(ephemeral.Export(X509ContentType.Pfx), null);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        leaf.Dispose();
        root.Dispose();
    }

    /// <summary>The bound entry supplies the same UUID from either supported attribute syntax.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BindAsync_TrustedDirectory_ReturnsTheBoundIdentityAndGroups(bool binary)
    {
        LdapDirectoryEntry entry = await ExchangeAsync(
            new LdapDirectoryClient(root),
            async (stream, token) =>
            {
                // Bind and SearchRequest structures follow RFC 4511 §4.2 and §4.5.1.
                Assert.Equal(
                    Packet(1, 0x60, Number(2, 3), StringValue(Dn), Tlv(0x80, "secret"u8.ToArray())),
                    await ReadPacketAsync(stream, token)
                );
                await stream.WriteAsync(
                    Tlv(
                        0x30,
                        Number(2, 1),
                        Tlv(0x61, Number(10, 0), StringValue(""), StringValue("")),
                        Tlv(0xa0, Tlv(0x30, StringValue("1.2.3"), Number(1, 255)))
                    ),
                    token
                );
                byte[] attributes = Tlv(
                    0x30,
                    StringValue("entryUUID"),
                    StringValue("objectGUID"),
                    StringValue("memberOf")
                );
                Assert.Equal(
                    Packet(
                        2,
                        0x63,
                        StringValue(Dn),
                        Number(10, 0),
                        Number(10, 0),
                        Number(2, 1),
                        Number(2, 5),
                        Number(1, 0),
                        Tlv(0x87, "objectClass"u8.ToArray()),
                        attributes
                    ),
                    await ReadPacketAsync(stream, token)
                );
                await stream.WriteAsync(
                    Entry(Dn, IdentityField(binary), Field("memberOf", StringValue(Group))),
                    token
                );
                await stream.WriteAsync(Result(2, 0x65), token);
            }
        );
        Assert.NotNull(entry);
        Assert.Equal(Id, entry.ObjectId);
        Assert.Equal([Group], entry.Groups);
    }

    /// <summary>Incomplete, ambiguous, oversized and unsuccessful responses cannot establish a directory identity.</summary>
    [Theory]
    [InlineData("credentials")]
    [InlineData("wrong-message")]
    [InlineData("wrong-dn")]
    [InlineData("missing-id")]
    [InlineData("multiple-ids")]
    [InlineData("two-entries")]
    [InlineData("referral")]
    [InlineData("truncated")]
    [InlineData("oversized")]
    [InlineData("indefinite")]
    [InlineData("unsuccessful-search")]
    public async Task BindAsync_InvalidDirectoryResponse_RefusesSignIn(string fault)
    {
        bool receivedBind = false;
        LdapDirectoryEntry entry = await ExchangeAsync(
            new LdapDirectoryClient(root),
            async (stream, token) =>
            {
                await ReadPacketAsync(stream, token);
                receivedBind = true;
                if (fault == "credentials")
                {
                    await stream.WriteAsync(Result(1, 0x61, 49), token);
                    return;
                }
                await stream.WriteAsync(Result(1, 0x61), token);
                await ReadPacketAsync(stream, token);
                byte[] normal = Entry(Dn, IdentityField(false));
                byte[] response = fault switch
                {
                    "wrong-message" => Packet(
                        3,
                        0x64,
                        StringValue(Dn),
                        Tlv(0x30, IdentityField(false))
                    ),
                    "wrong-dn" => Entry("uid=other,dc=test", IdentityField(false)),
                    "missing-id" => Entry(Dn, Field("memberOf", StringValue(Group))),
                    "multiple-ids" => Entry(
                        Dn,
                        IdentityField(false),
                        Field("objectGUID", Tlv(4, Guid.NewGuid().ToByteArray()))
                    ),
                    "two-entries" => [.. normal, .. normal, .. Result(2, 0x65)],
                    "referral" => Packet(2, 0x73, StringValue("ldap://example.test")),
                    "truncated" => [0x30, 20, 0x02, 1, 2],
                    "oversized" => [0x30, 0x83, 0x04, 0x00, 0x01],
                    "indefinite" =>
                    [
                        .. Tlv(
                            0x30,
                            Number(2, 2),
                            [
                                0x64,
                                0x80,
                                .. StringValue(Dn),
                                .. Tlv(0x30, IdentityField(false)),
                                0,
                                0,
                            ]
                        ),
                        .. Result(2, 0x65),
                    ],
                    _ => [.. normal, .. Result(2, 0x65, 4)],
                };
                await stream.WriteAsync(response, token);
            }
        );
        Assert.True(receivedBind);
        Assert.Null(entry);
    }

    /// <summary>Both a trusted certificate chain and matching hostname must precede any bind.</summary>
    [Theory]
    [InlineData(true, "127.0.0.1")]
    [InlineData(false, "localhost")]
    public async Task BindAsync_CertificateRejected_DoesNotSendTheBind(bool trustRoot, string host)
    {
        bool sent = false;
        LdapDirectoryEntry entry = await ExchangeAsync(
            trustRoot ? new LdapDirectoryClient(root) : new LdapDirectoryClient(),
            async (stream, token) =>
            {
                byte[] frame = new byte[1];
                sent = await stream.ReadAsync(frame, token) > 0;
            },
            host: host
        );
        Assert.Null(entry);
        Assert.False(sent);
    }

    /// <summary>Caller cancellation interrupts a directory that stalls after accepting the bind.</summary>
    [Fact]
    public async Task BindAsync_CallerCancelsPendingRequest_PropagatesCancellation()
    {
        using CancellationTokenSource cancellation = new(TimeSpan.FromSeconds(10));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ExchangeAsync(
                new LdapDirectoryClient(root),
                async (stream, token) =>
                {
                    await ReadPacketAsync(stream, token);
                    cancellation.Cancel();
                },
                stoppingToken: cancellation.Token
            )
        );
    }

    /// <summary>Invalid credentials are rejected before a connection can send anything to the directory.</summary>
    [Theory]
    [InlineData("kai", "")]
    [InlineData("kai,ou=other", "secret")]
    public async Task BindAsync_InvalidCredentials_RefusesBeforeConnecting(
        string userName,
        string password
    )
    {
        using TcpListener listener = new(IPAddress.Loopback, 0);
        listener.Start();
        LdapOptions options = Options("localhost", listener);
        Assert.Null(
            await new LdapDirectoryClient(root).BindAsync(options, userName, password, default)
        );
        Assert.False(listener.Pending());
    }

    private static LdapOptions Options(string host, TcpListener listener) =>
        new()
        {
            Enable = true,
            Host = host,
            Port = ((IPEndPoint)listener.LocalEndpoint).Port,
            UserDnTemplate = "uid={username},ou=people,dc=example,dc=test",
            GroupMappings = [$"{Guid.NewGuid()}|{Group}"],
        };

    private async Task<LdapDirectoryEntry> ExchangeAsync(
        LdapDirectoryClient client,
        Func<SslStream, CancellationToken, Task> respond,
        string host = "localhost",
        CancellationToken stoppingToken = default
    )
    {
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(15));
        using TcpListener listener = new(IPAddress.Loopback, 0);
        listener.Start();
        Task server = ServeAsync();
        try
        {
            LdapOptions options = Options(host, listener);
            return await client.BindAsync(options, "kai", "secret", stoppingToken);
        }
        finally
        {
            listener.Stop();
            await server;
        }

        async Task ServeAsync()
        {
            try
            {
                using TcpClient accepted = await listener.AcceptTcpClientAsync(deadline.Token);
                await using SslStream tls = new(accepted.GetStream());
                await tls.AuthenticateAsServerAsync(
                    new SslServerAuthenticationOptions { ServerCertificate = leaf },
                    deadline.Token
                );
                await respond(tls, deadline.Token);
            }
            catch (Exception e)
                when (e
                        is AuthenticationException
                            or IOException
                            or SocketException
                            or ObjectDisposedException
                )
            {
                // An untrusted peer closes the handshake before an LDAP message is sent.
            }
        }
    }

    // These fixtures use the definite lengths and primitive octet strings of RFC 4511 §5.1.
    private static byte[] Number(byte tag, byte number) => [tag, 1, number];

    private static byte[] StringValue(string value) => Tlv(4, Encoding.UTF8.GetBytes(value));

    private static byte[] IdentityField(bool binary) =>
        binary
            ? Field("objectGUID", Tlv(4, Id.ToByteArray()))
            : Field("entryUUID", StringValue(Id.ToString()));

    private static byte[] Field(string name, params byte[][] values) =>
        Tlv(0x30, StringValue(name), Tlv(0x31, values));

    private static byte[] Entry(string dn, params byte[][] fields) =>
        Packet(2, 0x64, StringValue(dn), Tlv(0x30, fields));

    private static byte[] Result(byte id, byte op, byte code = 0) =>
        Packet(id, op, Number(10, code), StringValue(""), StringValue(""));

    private static byte[] Packet(byte id, byte op, params byte[][] fields) =>
        Tlv(0x30, Number(2, id), Tlv(op, fields));

    private static byte[] Tlv(byte tag, params byte[][] contents)
    {
        byte[] data = contents.SelectMany(v => v).ToArray();
        return data.Length < 128
            ? [tag, (byte)data.Length, .. data]
            : [tag, 0x81, checked((byte)data.Length), .. data];
    }

    private static async Task<byte[]> ReadPacketAsync(
        Stream stream,
        CancellationToken stoppingToken
    )
    {
        byte[] header = new byte[2];
        await stream.ReadExactlyAsync(header, stoppingToken);
        Assert.Equal(0x30, header[0]);
        int length = header[1];
        Assert.InRange(length, 1, 127);
        byte[] body = new byte[length];
        await stream.ReadExactlyAsync(body, stoppingToken);
        return [.. header, .. body];
    }
}
