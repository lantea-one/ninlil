using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire.Records;

// Define our namespace.
namespace Ninlil.Dns.Common.Wire.MasterFile;

/// <summary>Converts service binding parameters and geographic coordinates to and from zone-file fields.</summary>
internal static class ServicePresentation
{
    private static readonly string[] Keys =
    [
        "mandatory",
        "alpn",
        "no-default-alpn",
        "port",
        "ipv4hint",
        "ech",
        "ipv6hint",
        "dohpath",
        "ohttp",
    ];
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    internal static IDnsRecordData Parse(
        DnsResourceRecordTypeEnum type,
        IReadOnlyList<string> fields,
        DnsName origin
    )
    {
        if (type == DnsResourceRecordTypeEnum.Loc)
            return ParseLocation(fields);
        if (fields.Count < 2)
            throw new FormatException("Expected priority and target name.");
        ushort priority = Number(fields[0]);
        var parameters = new SortedDictionary<ushort, byte[]>();
        foreach (string field in fields.Skip(2))
        {
            int equals = field.IndexOf('=');
            string keyName = equals < 0 ? field : field[..equals];
            ushort key = Key(keyName);
            // RFC 9460 §§7.2, 7.3 and 8 prohibit escapes in these named presentations.
            if (
                keyName is ("mandatory" or "port" or "ipv4hint" or "ipv6hint")
                && field.Contains((char)92)
            )
                throw new FormatException("Escapes are invalid in this SvcParam.");
            byte[] value = equals < 0 ? [] : MasterFileText.Bytes(field[(equals + 1)..]);
            // RFC 9460 §2.1 uses opaque wire bytes for numeric keys, even for a registered number.
            if (!keyName.StartsWith("key", StringComparison.Ordinal))
                value = ParseValue(key, value);
            if (value.Length > ushort.MaxValue || !parameters.TryAdd(key, value))
                throw new FormatException("Invalid or duplicate SvcParam.");
        }
        foreach (var pair in parameters)
            _ = FormatValue(pair.Key, pair.Value);
        if (priority != 0 && parameters.ContainsKey(2) && !parameters.ContainsKey(1))
            throw new FormatException("no-default-alpn requires alpn.");
        if (
            priority != 0
            && parameters.TryGetValue(0, out var mandatory)
            && Numbers(mandatory).Any(key => !parameters.ContainsKey(key))
        )
            throw new FormatException("Missing mandatory SvcParam.");
        return new ServiceBindingRecordData(
            priority,
            MasterFileText.Name(fields[1], origin),
            parameters.Select(p => new SvcbParameter(p.Key, p.Value)).ToList()
        );
    }

    internal static string Format(
        DnsResourceRecordTypeEnum type,
        IDnsRecordData data,
        DnsName origin
    )
    {
        if (data is LocRecordData loc)
            return FormattableString.Invariant(
                $"{Coordinate(loc.LatitudeDegrees, true)} {Coordinate(loc.LongitudeDegrees, false)} {loc.AltitudeMeters:0.##}m {loc.DiameterMeters:0.##}m {loc.HorizontalPrecisionMeters:0.##}m {loc.VerticalPrecisionMeters:0.##}m"
            );
        var svc = (ServiceBindingRecordData)data;
        List<string> fields =
        [
            svc.Priority.ToString(Invariant),
            MasterFileText.FormatName(svc.TargetName, origin),
        ];
        foreach (var parameter in svc.Parameters.OrderBy(p => p.Key))
        {
            string value = FormatValue(parameter.Key, parameter.Value);
            fields.Add(KeyName(parameter.Key) + (value.Length == 0 ? "" : "=" + value));
        }
        return string.Join(' ', fields);
    }

    private static ushort Number(string text) =>
        ushort.TryParse(text, NumberStyles.None, Invariant, out ushort number)
            ? number
            : throw new FormatException("Expected an unsigned 16-bit number.");

    private static ushort Key(string name)
    {
        int known = Array.IndexOf(Keys, name);
        if (known >= 0)
            return (ushort)known;
        if (
            name.StartsWith("key", StringComparison.Ordinal)
            && name.Length > 3
            && (name.Length == 4 || name[3] != '0')
        )
        {
            ushort number = Number(name[3..]);
            if (number != ushort.MaxValue)
                return number;
        }
        throw new FormatException("Unknown SvcParam key.");
    }

    private static string KeyName(ushort key) =>
        key < Keys.Length ? Keys[key] : "key" + key.ToString(Invariant);

    private static byte[] UInt16(ushort n) => [(byte)(n >> 8), (byte)n];

    private static string Ascii(byte[] bytes) =>
        bytes.Any(b => b > 127)
            ? throw new FormatException("Expected ASCII parameter.")
            : Encoding.ASCII.GetString(bytes);

    private static byte[] ParseValue(ushort key, byte[] bytes)
    {
        switch (key)
        {
            case 0:
                var keys = Ascii(bytes).Split(',').Select(Key).Order().ToArray();
                if (keys[0] == 0 || keys.Distinct().Count() != keys.Length)
                    throw new FormatException("Invalid mandatory key list.");
                return keys.SelectMany(UInt16).ToArray();
            case 1:
                List<byte> ids = [];
                List<byte> id = [];
                for (int i = 0; i < bytes.Length; i++)
                {
                    if (bytes[i] == ',')
                    {
                        Append();
                        continue;
                    }
                    if (bytes[i] == '\\' && (++i >= bytes.Length || bytes[i] is not (44 or 92)))
                        throw new FormatException("Invalid ALPN escape.");
                    id.Add(bytes[i]);
                }
                Append();
                return ids.ToArray();
                void Append()
                {
                    if (id.Count is 0 or > 255)
                        throw new FormatException("Invalid ALPN ID length.");
                    ids.Add((byte)id.Count);
                    ids.AddRange(id);
                    id.Clear();
                }
            case 3:
                return UInt16(Number(Ascii(bytes)));
            case 4:
            case 6:
                return Ascii(bytes)
                    .Split(',')
                    .SelectMany(s =>
                    {
                        if (
                            !IPAddress.TryParse(s, out var ip)
                            || s.Contains('%')
                            || (
                                key == 4
                                    ? ip.AddressFamily != AddressFamily.InterNetwork
                                        || ip.ToString() != s
                                    : ip.AddressFamily != AddressFamily.InterNetworkV6
                                        || s.Contains('[')
                            )
                        )
                            throw new FormatException("Invalid address hint.");
                        return ip.GetAddressBytes();
                    })
                    .ToArray();
            case 5:
                return Convert.FromBase64String(Ascii(bytes));
            default:
                return bytes;
        }
    }

    private static ushort[] Numbers(byte[] bytes)
    {
        if (bytes.Length == 0 || bytes.Length % 2 != 0)
            throw new FormatException("Invalid 16-bit list.");
        var numbers = new ushort[bytes.Length / 2];
        for (int i = 0; i < numbers.Length; i++)
            numbers[i] = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(i * 2));
        return numbers;
    }

    private static string FormatValue(ushort key, byte[] bytes)
    {
        switch (key)
        {
            case 0:
                var keys = Numbers(bytes);
                if (
                    keys[0] == 0
                    || keys[^1] == 65535
                    || !keys.SequenceEqual(keys.Distinct().Order())
                )
                    throw new FormatException("Invalid mandatory key order.");
                return string.Join(',', keys.Select(KeyName));
            case 1:
                if (bytes.Length == 0)
                    throw new FormatException("Missing ALPN ID.");
                List<byte> list = [];
                for (int i = 0; i < bytes.Length; )
                {
                    int length = bytes[i++];
                    if (length == 0 || length > bytes.Length - i)
                        throw new FormatException("Invalid ALPN ID length.");
                    if (list.Count > 0)
                        list.Add(44);
                    foreach (byte b in bytes.AsSpan(i, length))
                    {
                        if (b is 44 or 92)
                            list.Add(92);
                        list.Add(b);
                    }
                    i += length;
                }
                return MasterFileText.Quote(list.ToArray());
            case 2:
            case 8:
                return bytes.Length == 0
                    ? ""
                    : throw new FormatException("Unexpected parameter value.");
            case 3:
                return bytes.Length == 2
                    ? BinaryPrimitives.ReadUInt16BigEndian(bytes).ToString(Invariant)
                    : throw new FormatException("Invalid port length.");
            case 4:
            case 6:
                int width = key == 4 ? 4 : 16;
                if (bytes.Length == 0 || bytes.Length % width != 0)
                    throw new FormatException("Invalid address list length.");
                return string.Join(
                    ',',
                    bytes.Chunk(width).Select(b => new IPAddress(b).ToString())
                );
            case 5:
                return Convert.ToBase64String(bytes);
            default:
                return MasterFileText.Quote(bytes);
        }
    }

    private static LocRecordData ParseLocation(IReadOnlyList<string> fields)
    {
        int index = 0;
        string Next() =>
            index < fields.Count
                ? fields[index++]
                : throw new FormatException("Incomplete LOC record.");
        double Angle(string positive, string negative, int maximum)
        {
            if (!int.TryParse(Next(), NumberStyles.None, Invariant, out int degrees))
                throw new FormatException("Invalid degrees.");
            decimal seconds = 0;
            int minutes = 0;
            string direction = Next().ToUpperInvariant();
            if (direction != positive && direction != negative)
            {
                if (
                    !int.TryParse(direction, NumberStyles.None, Invariant, out minutes)
                    || minutes >= 60
                )
                    throw new FormatException("Invalid minutes.");
                direction = Next().ToUpperInvariant();
                if (direction != positive && direction != negative)
                {
                    seconds = DecimalValue(direction, false, 3);
                    if (seconds >= 60)
                        throw new FormatException("Invalid seconds.");
                    direction = Next().ToUpperInvariant();
                }
            }
            if (
                direction != positive && direction != negative
                || degrees > maximum
                || degrees == maximum && (minutes != 0 || seconds != 0)
            )
                throw new FormatException("Invalid coordinate.");
            return (double)(degrees + (minutes * 60 + seconds) / 3600)
                * (direction == negative ? -1 : 1);
        }
        double Meters(bool altitude)
        {
            string token = Next();
            decimal value = DecimalValue(token.EndsWith('m') ? token[..^1] : token, altitude, 2);
            if (altitude ? value is < -100000 or > 42849672.95m : value is < 0 or > 90000000)
                throw new FormatException("LOC measurement out of range.");
            return (double)value;
        }
        // RFC 1876 §3 supplies the default diameter, horizontal precision and vertical precision.
        var result = new LocRecordData(
            Angle("N", "S", 90),
            Angle("E", "W", 180),
            Meters(true),
            index < fields.Count ? Meters(false) : 1,
            index < fields.Count ? Meters(false) : 10000,
            index < fields.Count ? Meters(false) : 10
        );
        if (index != fields.Count)
            throw new FormatException("Unexpected LOC field.");
        return result;
    }

    private static decimal DecimalValue(string text, bool signed, int precision)
    {
        int dot = text.IndexOf('.');
        if (
            dot >= 0 && text.Length - dot - 1 > precision
            || !decimal.TryParse(
                text,
                NumberStyles.AllowDecimalPoint
                    | (signed ? NumberStyles.AllowLeadingSign : NumberStyles.None),
                Invariant,
                out decimal value
            )
        )
            throw new FormatException("Invalid decimal field.");
        return value;
    }

    private static string Coordinate(double value, bool latitude)
    {
        long millis = (long)Math.Round(Math.Abs(value) * 3600000);
        char dir = latitude ? (value < 0 ? 'S' : 'N') : (value < 0 ? 'W' : 'E');
        return FormattableString.Invariant(
            $"{millis / 3600000} {millis / 60000 % 60} {millis % 60000 / 1000m:0.###} {dir}"
        );
    }
}
