using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire.Records;

// Define our namespace.
namespace Ninlil.Dns.Common.Wire.MasterFile;

/// <summary>Maps master-file numeric fields and opaque octet strings into Ninlil's DNSSEC and certificate record models.</summary>
internal static class SecurityPresentation
{
    private const string Base32Alphabet = "0123456789ABCDEFGHIJKLMNOPQRSTUV";

    /// <summary>Parses individual fields after the master-file reader handles grouping and comments.</summary>
    internal static IDnsRecordData Parse(
        DnsResourceRecordTypeEnum type,
        IReadOnlyList<string> fields,
        DnsName origin
    )
    {
        string Field(int index) =>
            index < fields.Count
                ? fields[index]
                : throw new FormatException("Missing record field.");
        byte B(int index) =>
            byte.TryParse(
                Field(index),
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out byte value
            )
                ? value
                : throw new FormatException("Expected an unsigned byte.");
        ushort U(int index) =>
            ushort.TryParse(
                Field(index),
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out ushort value
            )
                ? value
                : throw new FormatException("Expected an unsigned 16-bit integer.");
        string Tail(int index)
        {
            _ = Field(index);
            return string.Concat(fields.Skip(index));
        }
        byte[] Hex(int index) => Convert.FromHexString(Tail(index));
        byte[] Base64(int index) => Convert.FromBase64String(Tail(index));
        byte[] Salt(int index)
        {
            byte[] salt = Field(index) == "-" ? [] : Convert.FromHexString(Field(index));
            if (salt.Length > 255)
                throw new FormatException("NSEC3 salt exceeds 255 octets.");
            return salt;
        }
        DnsResourceRecordTypeEnum[] Types(int index) =>
            fields.Skip(index).Select(MasterFileText.Type).Distinct().Order().ToArray();
        switch (type)
        {
            case DnsResourceRecordTypeEnum.DS:
            case DnsResourceRecordTypeEnum.Cds:
                return new DsRecordData(U(0), Algorithm(Field(1)), B(2), Hex(3));
            case DnsResourceRecordTypeEnum.DnsKey:
            case DnsResourceRecordTypeEnum.CdnsKey:
                ushort flags = U(0);
                // RFC 4034 §2.1.2 fixes the protocol octet at 3. Preserve every flag the typed wire codec supports.
                if ((flags & ~385) != 0 || B(1) != 3)
                    throw new FormatException("Unsupported DNSKEY flags or protocol.");
                return new DnsKeyRecordData(
                    (flags & 256) != 0,
                    (flags & 1) != 0,
                    Algorithm(Field(2)),
                    Base64(3),
                    (flags & 128) != 0
                );
            case DnsResourceRecordTypeEnum.Tlsa:
            case DnsResourceRecordTypeEnum.SmimeA:
                return new TlsaRecordData(B(0), B(1), B(2), Hex(3));
            case DnsResourceRecordTypeEnum.SshFp:
                return new SshfpRecordData(B(0), B(1), Hex(2));
            case DnsResourceRecordTypeEnum.Cert:
                return new CertRecordData(CertType(Field(0)), U(1), Algorithm(Field(2)), Base64(3));
            case DnsResourceRecordTypeEnum.OpenPgpKey:
                return new OpenPgpKeyRecordData(Base64(0));
            case DnsResourceRecordTypeEnum.IpSecKey:
                byte gateway = B(1);
                byte algorithm = B(2);
                string text = Field(3);
                IPAddress address = null;
                DnsName name = null;
                switch (gateway)
                {
                    case 0 when text == ".":
                        break;
                    case 1:
                    case 2:
                        if (
                            !IPAddress.TryParse(text, out address)
                            || text.Contains('%')
                            || address.AddressFamily
                                != (
                                    gateway == 1
                                        ? AddressFamily.InterNetwork
                                        : AddressFamily.InterNetworkV6
                                )
                        )
                            throw new FormatException(
                                "IPSECKEY gateway address has the wrong family."
                            );
                        break;
                    case 3:
                        name = MasterFileText.Name(text, origin);
                        break;
                    default:
                        throw new FormatException("Invalid IPSECKEY gateway.");
                }
                if (algorithm == 0 && fields.Count != 4)
                    throw new FormatException("IPSECKEY algorithm 0 has no key.");
                return new IpSecKeyRecordData(
                    B(0),
                    gateway,
                    algorithm,
                    address,
                    name,
                    algorithm == 0 ? [] : Base64(4)
                );
            case DnsResourceRecordTypeEnum.RrSig:
                return new RrSigRecordData(
                    MasterFileText.Type(Field(0)),
                    Algorithm(Field(1)),
                    B(2),
                    MasterFileText.Time(Field(3)),
                    Timestamp(Field(4)),
                    Timestamp(Field(5)),
                    U(6),
                    MasterFileText.Name(Field(7), origin),
                    Base64(8)
                );
            case DnsResourceRecordTypeEnum.Nsec:
                _ = Field(1);
                return new NsecRecordData(MasterFileText.Name(Field(0), origin), Types(1));
            case DnsResourceRecordTypeEnum.Nsec3:
                return new Nsec3RecordData(
                    B(0),
                    false,
                    U(2),
                    Salt(3),
                    DecodeBase32(Field(4)),
                    Types(5)
                )
                {
                    Flags = B(1),
                };
            case DnsResourceRecordTypeEnum.Nsec3Param when fields.Count == 4:
                return new Nsec3ParamRecordData(B(0), U(2), Salt(3)) { Flags = B(1) };
            default:
                throw new FormatException("Unexpected record type or field count.");
        }
    }

    /// <summary>Formats the stored fields using decimal numbers, relative DNS names and their standard binary encodings.</summary>
    internal static string Format(
        DnsResourceRecordTypeEnum type,
        IDnsRecordData data,
        DnsName origin
    )
    {
        string Name(DnsName name) => MasterFileText.FormatName(name, origin);
        static string Join(params object[] values) =>
            string.Join(" ", values.Select(v => Convert.ToString(v, CultureInfo.InvariantCulture)))
                .TrimEnd();
        static string Hex(byte[] bytes) => Convert.ToHexString(bytes);
        static string Salt(byte[] bytes) => bytes.Length == 0 ? "-" : Hex(bytes);
        static string Base64(byte[] bytes) => Convert.ToBase64String(bytes);
        static string Types(IReadOnlyList<DnsResourceRecordTypeEnum> types) =>
            string.Join(" ", types.Select(MasterFileText.TypeName));
        return data switch
        {
            DsRecordData d => Join(d.KeyTag, (byte)d.Algorithm, d.DigestType, Hex(d.Digest)),
            DnsKeyRecordData d => Join(
                (d.IsZoneKey ? 256 : 0) | (d.IsRevoked ? 128 : 0) | (d.IsSecureEntryPoint ? 1 : 0),
                3,
                (byte)d.Algorithm,
                Base64(d.PublicKey)
            ),
            TlsaRecordData d => Join(
                d.CertificateUsage,
                d.Selector,
                d.MatchingType,
                Hex(d.CertificateAssociationData)
            ),
            SshfpRecordData d => Join(d.Algorithm, d.FingerprintType, Hex(d.Fingerprint)),
            CertRecordData d => Join(
                d.CertificateType,
                d.KeyTag,
                (byte)(d.Algorithm ?? 0),
                Base64(d.Certificate)
            ),
            OpenPgpKeyRecordData d => Base64(d.KeyData),
            IpSecKeyRecordData d => Join(
                d.Precedence,
                d.GatewayType,
                d.Algorithm,
                d.GatewayType switch
                {
                    0 => ".",
                    1 or 2 => d.GatewayAddress.ToString(),
                    3 => Name(d.GatewayName),
                    _ => throw new FormatException("Invalid gateway type."),
                },
                Base64(d.PublicKey)
            ),
            RrSigRecordData d => Join(
                MasterFileText.TypeName(d.TypeCovered),
                (byte)d.Algorithm,
                d.Labels,
                d.OriginalTimeToLiveSeconds,
                Date(d.SignatureExpiration),
                Date(d.SignatureInception),
                d.KeyTag,
                Name(d.SignerName),
                Base64(d.Signature)
            ),
            NsecRecordData d => Join(Name(d.NextDomainName), Types(d.Types)),
            Nsec3RecordData d => Join(
                d.HashAlgorithm,
                d.Flags,
                d.Iterations,
                Salt(d.Salt),
                EncodeBase32(d.NextHashedOwnerName),
                Types(d.Types)
            ),
            Nsec3ParamRecordData d => Join(d.HashAlgorithm, d.Flags, d.Iterations, Salt(d.Salt)),
            _ => throw new FormatException($"Invalid data for {type}."),
        };
    }

    private static ushort CertType(string text) =>
        text.ToUpperInvariant() switch
        {
            "PKIX" => 1,
            "SPKI" => 2,
            "PGP" => 3,
            "IPKIX" => 4,
            "ISPKI" => 5,
            "IPGP" => 6,
            "ACPKIX" => 7,
            "IACPKIX" => 8,
            "URI" => 253,
            "OID" => 254,
            _ when ushort.TryParse(
                    text,
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out ushort number
                ) => number,
            _ => throw new FormatException("Unknown CERT type."),
        };

    private static DnssecAlgorithmEnum Algorithm(string text)
    {
        if (byte.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out byte number))
            return (DnssecAlgorithmEnum)number;
        return text.ToUpperInvariant() switch
        {
            "DELETE" => 0,
            "RSAMD5" => (DnssecAlgorithmEnum)1,
            "DH" => (DnssecAlgorithmEnum)2,
            "DSA" => (DnssecAlgorithmEnum)3,
            "RSASHA1" => (DnssecAlgorithmEnum)5,
            "DSA-NSEC3-SHA1" => (DnssecAlgorithmEnum)6,
            "RSASHA1-NSEC3-SHA1" => (DnssecAlgorithmEnum)7,
            "RSASHA256" => (DnssecAlgorithmEnum)8,
            "RSASHA512" => (DnssecAlgorithmEnum)10,
            "ECC-GOST" => (DnssecAlgorithmEnum)12,
            "ECDSAP256SHA256" => (DnssecAlgorithmEnum)13,
            "ECDSAP384SHA384" => (DnssecAlgorithmEnum)14,
            "ED25519" => (DnssecAlgorithmEnum)15,
            "ED448" => (DnssecAlgorithmEnum)16,
            "INDIRECT" => (DnssecAlgorithmEnum)252,
            "PRIVATEDNS" => (DnssecAlgorithmEnum)253,
            "PRIVATEOID" => (DnssecAlgorithmEnum)254,
            _ => throw new FormatException("Unknown DNSSEC algorithm."),
        };
    }

    // RFC 4034 §3.2 allows unsigned epoch seconds or fourteen UTC calendar digits.
    private static uint Timestamp(string text)
    {
        if (
            uint.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out uint seconds)
            && text.Length != 14
        )
            return seconds;
        if (
            DateTimeOffset.TryParseExact(
                text,
                "yyyyMMddHHmmss",
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal,
                out DateTimeOffset time
            ) && time.ToUnixTimeSeconds() is >= 0 and <= uint.MaxValue
        )
            return (uint)time.ToUnixTimeSeconds();
        throw new FormatException("Invalid signature time.");
    }

    private static string Date(uint seconds) =>
        DateTimeOffset
            .FromUnixTimeSeconds(seconds)
            .ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);

    // RFC 5155 §3.3 encodes the next hashed owner in unpadded base32hex.
    private static string EncodeBase32(byte[] bytes)
    {
        var output = new StringBuilder();
        int bits = 0,
            acc = 0;
        foreach (byte value in bytes)
        {
            acc = (acc << 8) | value;
            bits += 8;
            while (bits >= 5)
            {
                bits -= 5;
                output.Append(Base32Alphabet[(acc >> bits) & 31]);
            }
        }
        if (bits > 0)
            output.Append(Base32Alphabet[(acc << (5 - bits)) & 31]);
        return output.ToString();
    }

    private static byte[] DecodeBase32(string text)
    {
        if (text.Length is 0 or > 408)
            throw new FormatException("Invalid hashed owner length.");
        byte[] bytes = new byte[text.Length * 5 / 8];
        int bits = 0,
            acc = 0,
            index = 0;
        foreach (char c in text)
        {
            int digit = Base32Alphabet.IndexOf(char.ToUpperInvariant(c));
            if (digit < 0)
                throw new FormatException("Invalid base32hex digit.");
            acc = (acc << 5) | digit;
            bits += 5;
            if (bits >= 8)
            {
                bits -= 8;
                bytes[index++] = (byte)(acc >> bits);
            }
        }
        if (bits >= 5 || (acc & ((1 << bits) - 1)) != 0)
            throw new FormatException("Invalid base32hex tail.");
        return bytes;
    }
}
