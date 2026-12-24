using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Server.Core.Forwarding;

// Define our namespace.
namespace Ninlil.Dns.Server.Forwarding;

/// <summary>
///     Startup policy shared by forwarder registration, configuration writes and the endpoint
///     cache. The policy stays fixed for the lifetime of the clients and their connection pools.
/// </summary>
public sealed class ForwardingProxy
{
    internal ForwardingProxy(string value)
    {
        if (string.IsNullOrEmpty(value))
            return;

        // Check the original authority too. URI normalization can hide an empty user name
        // or a path made of dot segments. Never include the supplied value in errors.
        string authority = value.EndsWith('/') ? value[..^1] : value;
        int portSeparator = authority.LastIndexOf(':');
        if (
            !Uri.TryCreate(value, UriKind.Absolute, out Uri uri)
            || uri.Scheme is not ("http" or "socks5")
            || !value.StartsWith(uri.Scheme + "://", StringComparison.OrdinalIgnoreCase)
            || value.Any(c =>
                char.IsWhiteSpace(c) || char.IsControl(c) || c is '\\' or '@' or '?' or '#'
            )
            || uri.HostNameType
                is not (UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6)
            || authority.AsSpan(uri.Scheme.Length + 3).Contains('/')
            || portSeparator <= uri.Scheme.Length + 3
            || !ushort.TryParse(authority.AsSpan(portSeparator + 1), out ushort port)
            || port == 0
            || uri.Port != port
        )
            throw new InvalidOperationException(
                "DnsServer:Forwarding:ProxyUrl must be http://host:port or socks5://host:port without credentials, path, query or fragment."
            );

        Address = uri;
    }

    internal Uri Address { get; }

    /// <summary>Whether configured upstream queries must go through a proxy.</summary>
    public bool Enabled => Address is not null;

    /// <summary>Rejects transports that would need a direct connection or a datagram relay.</summary>
    /// <exception cref="FormatException">The configured proxy cannot carry this forwarder.</exception>
    public void EnsureSupported(UpstreamForwarderDefinition definition)
    {
        if (!Enabled || definition.Protocol == UpstreamForwarderProtocolEnum.Https)
            return;

        if (Address.Scheme == "http")
            throw new FormatException("An HTTP proxy requires an https:// forwarder.");

        if (
            definition.Protocol == UpstreamForwarderProtocolEnum.Tls
            || (
                definition.Protocol == UpstreamForwarderProtocolEnum.Plain
                && definition.OriginalDefinitionString.StartsWith(
                    "tcp://",
                    StringComparison.OrdinalIgnoreCase
                )
            )
        )
            return;

        throw new FormatException(
            "A SOCKS5 proxy requires a tcp://, tls:// or https:// forwarder."
        );
    }
}
