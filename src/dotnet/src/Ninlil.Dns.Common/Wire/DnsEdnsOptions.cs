using Ninlil.Dns.Common.Enum;

// Define our namespace.
namespace Ninlil.Dns.Common.Wire;

/// <summary>
///     This class represents the EDNS(0) extension of a DNS message, defined by RFC 6891. On the
///     wire it is not a header field but an OPT pseudo-record in the Additional section. A
///     <see cref="Ninlil.Dns.Common.Wire.DnsMessage" /> without an OPT record has a
///     <see langword="null" /> <c>Edns</c> property, which tells a server the requester does not
///     speak EDNS(0).
/// </summary>
/// <param name="Version">
///     The EDNS version the sender implements. RFC 6891 defines only version 0; any other value
///     tells the receiver the sender speaks a version it does not understand.
/// </param>
/// <param name="RequestorPayloadSize">
///     The largest UDP response, in bytes, the requester says it can receive without falling back
///     to TCP.
/// </param>
/// <param name="DnssecOk">
///     Whether the requester set the "DNSSEC OK" (DO) bit, asking for DNSSEC signatures in the
///     answer.
/// </param>
/// <param name="Options">The individual EDNS(0) options attached to the message, if any.</param>
public record DnsEdnsOptions(
    byte Version,
    ushort RequestorPayloadSize,
    bool DnssecOk,
    IReadOnlyList<DnsEdnsOption> Options
)
{
    /// <summary>
    ///     Appends a diagnostic to a copy of these options. RFC 8914 §3 allows several errors
    ///     in one response, so existing diagnostics stay in place.
    /// </summary>
    /// <exception cref="ArgumentException">The options together exceed the OPT data length.</exception>
    public DnsEdnsOptions WithExtendedError(
        ExtendedDnsErrorCodeEnum infoCode,
        string extraText = ""
    )
    {
        DnsEdnsOption error = new ExtendedDnsError(infoCode, extraText).Encode();
        // Each option contributes two 16-bit header fields to the OPT record's RDLENGTH.
        const int headerSize = 2 * sizeof(ushort);
        int remaining = ushort.MaxValue - headerSize - error.Data.Length;
        foreach (DnsEdnsOption option in Options)
        {
            if (option.Data.Length > remaining - headerSize)
                throw new ArgumentException(
                    "The extended error does not fit alongside the existing EDNS options.",
                    nameof(extraText)
                );
            remaining -= headerSize + option.Data.Length;
        }
        return this with { Options = [.. Options, error] };
    }
}
