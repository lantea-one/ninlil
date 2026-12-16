using Ninlil.Dns.Common.Enum;

// Define our namespace.
namespace Ninlil.Dns.Common.Wire;

/// <summary>
///     Signals a TKEY query whose additional TKEY record has invalid data. The query pipeline
///     can answer FORMERR after its client checks without retaining any key material.
/// </summary>
public sealed class DnsTkeyFormatException : FormatException
{
    internal DnsTkeyFormatException(DnsMessage query, FormatException cause)
        : base("The TKEY query has malformed key exchange data.", cause)
    {
        Response = new DnsMessage
        {
            Id = query.Id,
            IsResponse = true,
            RecursionDesired = query.RecursionDesired,
            ResponseCode = DnsResponseCodeEnum.FormatError,
        };
    }

    /// <summary>The header-only error response for the decoded request ID.</summary>
    public DnsMessage Response { get; }
}
