// Define our namespace.
namespace Ninlil.Web.Models;

/// <summary>
///     This record is the web listener settings (configuration section <c>DnsServer:Web</c>) that
///     <c>GET /api/web-listen-settings</c> returns. The REST API, SignalR hub and DNS-over-HTTPS
///     share the same ports, certificate and HTTP/3 setting. A <c>PATCH</c> accepts the same fields, with the
///     certificate password in place of <c>pfxPasswordConfigured</c>. Every change needs a process
///     restart, because the HTTP and HTTPS sockets are bound once, at startup.
/// </summary>
/// <param name="HttpPort">The plain HTTP port. Defaults to 80.</param>
/// <param name="HttpsPort">The HTTPS port. Defaults to 443.</param>
/// <param name="ListenAddresses">
///     The IP addresses both ports bind, as configured; empty (the default) means every address.
/// </param>
/// <param name="Certificate">
///     The server certificate configuration, in the shape used for DNS-over-TLS and
///     DNS-over-QUIC, since all three use the same certificate settings.
/// </param>
/// <param name="EnableHttp3">
///     Whether startup configuration requests HTTP/3 on HTTPS. Defaults to false.
///     Negotiation requires QUIC and TLS 1.3 support.
/// </param>
public record WebListenSettingsDetail(
    int HttpPort,
    int HttpsPort,
    IReadOnlyList<string> ListenAddresses,
    TlsCertificateSettingsDetail Certificate,
    bool EnableHttp3
);
