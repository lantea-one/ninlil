using Ninlil.Dns.Common.Enum;
using Ninlil.Web.Models;
using Swashbuckle.AspNetCore.Filters;

// Define our namespace.
namespace Ninlil.Web.Examples.DnsLookup;

/// <summary>Shows an operator sending one address question to a DNS server on a custom port.</summary>
public sealed class DnsLookupRequestExample : IExamplesProvider<DnsLookupRequest>
{
    /// <inheritdoc/>
    public DnsLookupRequest GetExamples() =>
        new(
            "www.example.test.",
            DnsResourceRecordTypeEnum.A,
            "192.0.2.53:5353",
            DnsLookupTransport.Udp
        );
}

/// <summary>Illustrates the transport, flags and answer returned by the lookup tool.</summary>
public sealed class DnsLookupResultExample : IExamplesProvider<DnsLookupResult>
{
    /// <inheritdoc/>
    public DnsLookupResult GetExamples() =>
        new(
            "www.example.test.",
            DnsResourceRecordTypeEnum.A,
            DnsLookupTransport.Udp,
            "192.0.2.53",
            5353,
            4.2,
            "NOERROR",
            true,
            false,
            false,
            false,
            [new("www.example.test.", "A", "IN", 60, "192.0.2.2")],
            [],
            []
        );
}
