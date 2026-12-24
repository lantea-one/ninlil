using System.Text.Json.Serialization;
using Ninlil.Dns.Common.Enum;

// Define our namespace.
namespace Ninlil.Web.Models;

/// <summary>Transport selected for one diagnostic lookup, including a TCP-only option.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<DnsLookupTransport>))]
public enum DnsLookupTransport
{
    /// <summary>Use UDP and retry a truncated response over TCP.</summary>
    Udp,

    /// <summary>Start with TCP, without a UDP attempt.</summary>
    Tcp,

    /// <summary>DNS over TLS with certificate verification.</summary>
    Tls,

    /// <summary>DNS over HTTPS with a DNS message POST.</summary>
    Https,

    /// <summary>DNS over QUIC with certificate verification.</summary>
    Quic,

    /// <summary>DNSCrypt with the provider and key in the stamp.</summary>
    DnsCrypt,
}

/// <summary>One IN question sent directly to the selected server from the Ninlil host.</summary>
/// <param name="Name">A DNS name, including service names or the root dot.</param>
/// <param name="Type">A query type such as A, AAAA, MX or TXT.</param>
/// <param name="Server">Host with optional port, full DoH URL or DNSCrypt stamp. Bracket IPv6 addresses with ports.</param>
/// <param name="Transport">How to query the server.</param>
public sealed record DnsLookupRequest(
    [property: JsonRequired] string Name,
    [property: JsonRequired] DnsResourceRecordTypeEnum Type,
    [property: JsonRequired] string Server,
    [property: JsonRequired] DnsLookupTransport Transport
);

/// <summary>A record from a DNS reply in master-file presentation format.</summary>
/// <param name="Name">Absolute owner name.</param>
/// <param name="Type">Type mnemonic or TYPE followed by the numeric code.</param>
/// <param name="RecordClass">Class mnemonic or CLASS followed by the numeric code.</param>
/// <param name="Ttl">Time to live in seconds.</param>
/// <param name="Data">Presentation text or lossless hexadecimal data for an opaque value.</param>
public sealed record DnsLookupRecord(
    string Name,
    string Type,
    string RecordClass,
    uint Ttl,
    string Data
);

/// <summary>The upstream's reply, including negative DNS answers and the three resource record sections.</summary>
/// <param name="Name">The absolute question name.</param>
/// <param name="Type">The question type.</param>
/// <param name="Transport">The requested transport. UDP includes TCP fallback on truncation.</param>
/// <param name="ServerAddress">IP address used for the exchange.</param>
/// <param name="Port">Port used for the exchange.</param>
/// <param name="ElapsedMilliseconds">Elapsed time including host resolution and connection setup.</param>
/// <param name="ResponseCode">DNS response mnemonic or RCODE followed by its number.</param>
/// <param name="Authoritative">Whether the responder sets AA.</param>
/// <param name="Truncated">Whether the final response sets TC.</param>
/// <param name="RecursionAvailable">Whether the responder offers recursion.</param>
/// <param name="AuthenticData">The responder's AD flag. Ninlil does not validate this diagnostic answer.</param>
/// <param name="Answers">Records in the answer section in wire order.</param>
/// <param name="Authority">Authority records, including negative answer SOAs.</param>
/// <param name="Additional">Additional records, excluding protocol metadata such as EDNS.</param>
public sealed record DnsLookupResult(
    string Name,
    DnsResourceRecordTypeEnum Type,
    DnsLookupTransport Transport,
    string ServerAddress,
    int Port,
    double ElapsedMilliseconds,
    string ResponseCode,
    bool Authoritative,
    bool Truncated,
    bool RecursionAvailable,
    bool AuthenticData,
    IReadOnlyList<DnsLookupRecord> Answers,
    IReadOnlyList<DnsLookupRecord> Authority,
    IReadOnlyList<DnsLookupRecord> Additional
);
