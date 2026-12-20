using System.Buffers.Binary;
using System.Text;
using Ninlil.Dns.Common.Enum;

// Define our namespace.
namespace Ninlil.Dns.Common.Wire;

/// <summary>
///     Encodes and decodes the diagnostic carried by EDNS option 15 (RFC 8914 §2).
///     The DNS response code still determines the outcome of the query.
/// </summary>
/// <param name="InfoCode">The two-octet diagnostic code, including unknown values.</param>
/// <param name="ExtraText">Optional human-readable information, empty when omitted.</param>
public sealed record ExtendedDnsError(ExtendedDnsErrorCodeEnum InfoCode, string ExtraText = "")
{
    private static readonly UTF8Encoding Utf8 = new(false, true);

    /// <summary>Builds an EDNS option with a network-order info code followed by UTF-8 text.</summary>
    public DnsEdnsOption Encode()
    {
        ReadOnlySpan<char> text = ExtraText.AsSpan();
        int length = Utf8.GetByteCount(text);
        // The OPT RDLENGTH includes the option code and length as well as the info code.
        if (length > ushort.MaxValue - 6)
            throw new ArgumentException(
                "The extended error does not fit in an OPT record.",
                nameof(ExtraText)
            );
        byte[] data = new byte[sizeof(ushort) + length];
        BinaryPrimitives.WriteUInt16BigEndian(data, (ushort)InfoCode);
        Utf8.GetBytes(text, data.AsSpan(sizeof(ushort)));
        return new DnsEdnsOption((ushort)EdnsOptionCodeEnum.ExtendedDnsError, data);
    }

    /// <summary>Decodes the data portion of an Extended DNS Error option.</summary>
    /// <exception cref="FormatException">The info code is incomplete or the text is invalid UTF-8.</exception>
    public static ExtendedDnsError Decode(ReadOnlySpan<byte> data)
    {
        if (data.Length < sizeof(ushort))
            throw new FormatException("An extended DNS error requires a two-octet info code.");

        var code = (ExtendedDnsErrorCodeEnum)BinaryPrimitives.ReadUInt16BigEndian(data);
        try
        {
            return new ExtendedDnsError(code, Utf8.GetString(data[sizeof(ushort)..]));
        }
        catch (DecoderFallbackException ex)
        {
            throw new FormatException("Invalid UTF-8 in an extended DNS error.", ex);
        }
    }
}
