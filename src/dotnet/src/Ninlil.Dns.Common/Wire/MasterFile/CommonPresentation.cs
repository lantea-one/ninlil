using System.Globalization;
using System.Net;
using System.Net.Sockets;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire.Records;
using Rr = Ninlil.Dns.Common.Enum.DnsResourceRecordTypeEnum;

// Define our namespace.
namespace Ninlil.Dns.Common.Wire.MasterFile;

/// <summary>Converts the scalar, name, string and address fields of common zone record types.</summary>
internal static class CommonPresentation
{
    internal static IDnsRecordData Parse(Rr type, IReadOnlyList<string> fields, DnsName origin)
    {
        int count = fields.Count;
        DnsName Name(int index) => MasterFileText.Name(fields[index], origin);
        ushort Number(int index) => (ushort)Unsigned(fields[index], ushort.MaxValue);
        string String(int index) => CharacterString(fields[index]);
        // RFC 1035 §3.3.9 puts the 16-bit preference before the exchange name.
        return type switch
        {
            Rr.A when count == 1 => new ARecordData(Address(fields[0], false)),
            Rr.Aaaa when count == 1 => new AaaaRecordData(Address(fields[0], true)),
            Rr.NS when count == 1 => new NsRecordData(Name(0)),
            Rr.Cname when count == 1 => new CnameRecordData(Name(0)),
            Rr.Dname when count == 1 => new DnameRecordData(Name(0)),
            Rr.Ptr when count == 1 => new PtrRecordData(Name(0)),
            Rr.MX when count == 2 => new MxRecordData(Number(0), Name(1)),
            Rr.KX when count == 2 => new KxRecordData(Number(0), Name(1)),
            Rr.Afsdb when count == 2 => new AfsdbRecordData(Number(0), Name(1)),
            Rr.RP when count == 2 => new RpRecordData(Name(0), Name(1)),
            Rr.Txt when count > 0 => new TxtRecordData(fields.Select(CharacterString).ToArray()),
            Rr.Hinfo when count == 2 => new HinfoRecordData(String(0), String(1)),
            Rr.Soa when count == 7 => new SoaRecordData(
                Name(0),
                Name(1),
                Unsigned(fields[2], uint.MaxValue),
                MasterFileText.Time(fields[3]),
                MasterFileText.Time(fields[4]),
                MasterFileText.Time(fields[5]),
                MasterFileText.Time(fields[6])
            ),
            Rr.Srv when count == 4 => new SrvRecordData(Number(0), Number(1), Number(2), Name(3)),
            Rr.Naptr when count == 6 => new NaptrRecordData(
                Number(0),
                Number(1),
                String(2),
                String(3),
                String(4),
                Name(5)
            ),
            Rr.Uri when count == 3 => new UriRecordData(
                Number(0),
                Number(1),
                MasterFileText.Text(fields[2])
            ),
            Rr.Caa when count == 3 => Caa(fields),
            Rr.Eui48 when count == 1 => new Eui48RecordData(Eui(fields[0], 6)),
            Rr.Eui64 when count == 1 => new Eui64RecordData(Eui(fields[0], 8)),
            Rr.Apl => new AplRecordData(fields.Select(ParsePrefix).ToArray()),
            _ => throw new FormatException($"Unexpected fields for {type}."),
        };
    }

    internal static string Format(Rr type, IDnsRecordData data, DnsName origin)
    {
        string Name(DnsName value) => MasterFileText.FormatName(value, origin);
        string Quote(string value) => MasterFileText.Quote(value);
        return data switch
        {
            ARecordData a => a.Address.ToString(),
            AaaaRecordData a => a.Address.ToString(),
            NsRecordData n => Name(n.NameServer),
            CnameRecordData n => Name(n.Target),
            DnameRecordData n => Name(n.Target),
            PtrRecordData n => Name(n.Target),
            MxRecordData x => $"{x.Preference} {Name(x.Exchange)}",
            KxRecordData x => $"{x.Preference} {Name(x.Exchanger)}",
            AfsdbRecordData x => $"{x.Subtype} {Name(x.Hostname)}",
            RpRecordData x => $"{Name(x.Mailbox)} {Name(x.TextReference)}",
            TxtRecordData x => string.Join(' ', x.Values.Select(Quote)),
            HinfoRecordData x => $"{Quote(x.Cpu)} {Quote(x.OperatingSystem)}",
            SoaRecordData x =>
                $"{Name(x.PrimaryNameServer)} {Name(x.ResponsiblePersonMailbox)} {x.Serial} {x.RefreshSeconds} {x.RetrySeconds} {x.ExpireSeconds} {x.MinimumTtlSeconds}",
            SrvRecordData x => $"{x.Priority} {x.Weight} {x.Port} {Name(x.Target)}",
            NaptrRecordData x =>
                $"{x.Order} {x.Preference} {Quote(x.Flags)} {Quote(x.Services)} {Quote(x.RegularExpression)} {Name(x.Replacement)}",
            UriRecordData x => $"{x.Priority} {x.Weight} {Quote(x.Target)}",
            CaaRecordData x => $"{(x.IsCritical ? 128 : 0)} {x.Tag} {Quote(x.Value)}",
            Eui48RecordData x => BitConverter.ToString(x.Identifier),
            Eui64RecordData x => BitConverter.ToString(x.Identifier),
            AplRecordData x => string.Join(' ', x.Items.Select(FormatPrefix)),
            _ => throw new FormatException($"Unexpected typed data for {type}."),
        };
    }

    private static uint Unsigned(string text, uint maximum) =>
        uint.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out uint value)
        && value <= maximum
            ? value
            : throw new FormatException("Unsigned decimal field is out of range.");

    private static IPAddress Address(string text, bool ipv6)
    {
        if (
            !IPAddress.TryParse(text, out var address)
            || address.AddressFamily
                != (ipv6 ? AddressFamily.InterNetworkV6 : AddressFamily.InterNetwork)
            || (ipv6 ? text.Contains('%') || text.StartsWith('[') : address.ToString() != text)
        )
            throw new FormatException("Invalid address literal.");
        return address;
    }

    private static string CharacterString(string raw)
    {
        byte[] bytes = MasterFileText.Bytes(raw);
        if (bytes.Length > 255)
            throw new FormatException("Character-string exceeds 255 octets.");
        return MasterFileText.Text(raw);
    }

    private static CaaRecordData Caa(IReadOnlyList<string> fields)
    {
        uint flags = Unsigned(fields[0], 255);
        string tag = fields[1];
        // RFC 8659 §4.1.1 represents the tag as ASCII letters and digits.
        if (
            flags is not (0 or 128)
            || tag.Length is 0 or > 255
            || !tag.All(char.IsAsciiLetterOrDigit)
        )
            throw new FormatException("Invalid CAA flags or tag.");
        return new(flags == 128, tag, MasterFileText.Text(fields[2]));
    }

    private static byte[] Eui(string text, int size)
    {
        string[] octets = text.Split('-');
        if (octets.Length != size || octets.Any(o => o.Length != 2 || !o.All(Uri.IsHexDigit)))
            throw new FormatException("Invalid EUI octet sequence.");
        return Convert.FromHexString(string.Concat(octets));
    }

    private static AplItem ParsePrefix(string token)
    {
        bool negated = token.StartsWith('!');
        string prefix = negated ? token[1..] : token;
        int separator = prefix.IndexOf(':');
        int slash = prefix.LastIndexOf('/');
        if (separator < 1 || slash <= separator + 1)
            throw new FormatException("Invalid APL prefix.");
        ushort family = (ushort)Unsigned(prefix[..separator], ushort.MaxValue);
        if (family is not (1 or 2))
            throw new FormatException("Use generic RDATA for this APL address family.");
        byte[] bytes = Address(prefix[(separator + 1)..slash], family == 2).GetAddressBytes();
        byte length = (byte)Unsigned(prefix[(slash + 1)..], (uint)bytes.Length * 8);
        // RFC 3123 §§4.1–4.2 omit trailing zero octets even when the prefix is longer.
        int end = bytes.Length;
        while (end > 0 && bytes[end - 1] == 0)
            end--;
        return new(family, length, negated, bytes[..end]);
    }

    private static string FormatPrefix(AplItem item)
    {
        int length = item.AddressFamily switch
        {
            1 => 4,
            2 => 16,
            _ => throw new FormatException("Unknown APL family."),
        };
        if (item.AddressFamilyDependentPart.Length > length || item.PrefixLength > 8 * length)
            throw new FormatException("Invalid APL prefix.");
        byte[] bytes = new byte[length];
        item.AddressFamilyDependentPart.CopyTo(bytes, 0);
        return $"{(item.Negated ? "!" : "")}{item.AddressFamily}:{new IPAddress(bytes)}/{item.PrefixLength}";
    }
}
