using System.Globalization;
using System.Text;
using Ninlil.Dns.Common.Enum;

// Define our namespace.
namespace Ninlil.Dns.Common.Wire.MasterFile;

/// <summary>Shared lexical rules for owner names, TTLs and record-specific presentation fields.</summary>
public static class MasterFileText
{
    private static readonly UTF8Encoding Utf8 = new(false, true);

    /// <summary>Splits a single logical record without consuming quotes or escape sequences belonging to its fields.</summary>
    public static IReadOnlyList<string> Tokenize(string text)
    {
        var fields = new List<string>();
        var token = new StringBuilder();
        int depth = 0;
        Split(text, fields, token, ref depth);
        if (depth != 0)
            throw new FormatException("Missing closing parenthesis.");
        return fields;
    }

    // Escaped punctuation and quoted text are never delimiters. Keep raw tokens
    // so each codec can distinguish a literal dot from a DNS label boundary.
    internal static void Split(string line, List<string> fields, StringBuilder token, ref int depth)
    {
        bool quoted = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (c == '\\')
            {
                if (++i == line.Length)
                    throw new FormatException("Incomplete escape.");
                token.Append(c).Append(line[i]);
            }
            else if (c == '"')
            {
                quoted = !quoted;
                token.Append(c);
            }
            else if (!quoted && (c is '(' or ')' or ';' || char.IsWhiteSpace(c)))
            {
                Flush();
                if (c == ';')
                    break;
                if (c == '(')
                    depth++;
                if (c == ')' && --depth < 0)
                    throw new FormatException("Unexpected closing parenthesis.");
            }
            else
                token.Append(c);
        }
        if (quoted)
            throw new FormatException("Unterminated quoted string.");
        Flush();

        void Flush()
        {
            if (token.Length == 0)
                return;
            fields.Add(token.ToString());
            token.Clear();
        }
    }

    /// <summary>Resolves an owner or domain-valued field against the origin in effect on its line.</summary>
    public static DnsName Name(string token, DnsName origin)
    {
        if (token == "@")
            return origin ?? throw new FormatException("An origin is required for @.");
        if (string.IsNullOrEmpty(token))
            throw new FormatException("Expected a DNS name.");
        bool absolute = false;
        for (int i = 0; i < token.Length; i++)
        {
            absolute = token[i] == '.';
            if (token[i] == '\\')
            {
                if (++i == token.Length)
                    throw new FormatException("Incomplete name escape.");
                if (char.IsAsciiDigit(token[i]))
                {
                    _ = DecimalByte(token, i);
                    i += 2;
                }
            }
            else if (token[i] == '"')
                throw new FormatException("Unexpected quote in DNS name.");
        }
        if (!DnsName.TryParse(token, out var name))
            throw new FormatException("Invalid DNS name.");
        if (absolute)
            return name;
        if (origin is null)
            throw new FormatException("A relative name requires an origin.");
        return new DnsName([.. name.Labels, .. origin.Labels]);
    }

    /// <summary>Writes names below the origin relatively. A null origin always requests an absolute name.</summary>
    public static string FormatName(DnsName name, DnsName origin)
    {
        int count = name.Labels.Count;
        bool relative =
            origin is not null
            && count >= origin.Labels.Count
            && name.Suffix(count - origin.Labels.Count).Equals(origin);
        if (relative)
            count -= origin.Labels.Count;
        if (count == 0)
            return relative ? "@" : ".";
        var result = new StringBuilder();
        for (int i = 0; i < count; i++)
        {
            if (i != 0)
                result.Append('.');
            foreach (byte b in name.Labels[i])
                AppendEscaped(result, b, false);
        }
        if (!relative)
            result.Append('.');
        return result.ToString();
    }

    /// <summary>Decodes quoted or unquoted character-string data, including escaped octets (RFC 1035 §5.1).</summary>
    public static byte[] Bytes(string token)
    {
        int end = token.Length;
        int start = 0;
        if (token.StartsWith('"'))
        {
            if (end < 2 || token[^1] != '"')
                throw new FormatException("Unterminated quoted string.");
            start++;
            end--;
        }
        List<byte> bytes = [];
        for (int i = start; i < end; i++)
        {
            char c = token[i];
            if (c == '"')
                throw new FormatException("Unexpected quote in field.");
            if (c == '\\')
            {
                if (++i >= end)
                    throw new FormatException("Incomplete escape.");
                c = token[i];
                if (char.IsAsciiDigit(c))
                {
                    bytes.Add(DecimalByte(token, i));
                    i += 2;
                    continue;
                }
            }
            if (c <= 127)
                bytes.Add((byte)c);
            else
            {
                Rune rune = Rune.GetRuneAt(token, i);
                bytes.AddRange(Utf8.GetBytes(rune.ToString()));
                i += rune.Utf16SequenceLength - 1;
            }
        }
        return bytes.ToArray();
    }

    private static byte DecimalByte(string token, int i)
    {
        if (
            i + 3 > token.Length
            || !byte.TryParse(
                token.AsSpan(i, 3),
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out byte value
            )
        )
            throw new FormatException("A decimal escape needs three digits from 000 to 255.");
        return value;
    }

    /// <summary>Reads a character-string whose typed model requires valid UTF-8.</summary>
    public static string Text(string token) => Utf8.GetString(Bytes(token));

    /// <summary>Quotes UTF-8 text for one field.</summary>
    public static string Quote(string value) => Quote(Utf8.GetBytes(value));

    /// <summary>Writes an arbitrary octet string without turning its delimiters into syntax.</summary>
    public static string Quote(byte[] bytes)
    {
        var result = new StringBuilder("\"");
        foreach (byte b in bytes)
            AppendEscaped(result, b, true);
        return result.Append('"').ToString();
    }

    private static void AppendEscaped(StringBuilder result, byte value, bool quoted)
    {
        char c = (char)value;
        if (value < 32 || value > 126 || (!quoted && c == ' '))
        {
            result.Append('\\').Append(value.ToString("D3", CultureInfo.InvariantCulture));
            return;
        }
        if (c is '"' or '\\' || (!quoted && c is '.' or ';' or '(' or ')' or '$' or '@'))
            result.Append('\\');
        result.Append(c);
    }

    /// <summary>Reads an unsigned seconds field or a duration with week, day, hour, minute and second units.</summary>
    public static uint Time(string token)
    {
        if (token.Length == 0)
            throw new FormatException("Expected a time interval.");
        uint sum = 0;
        for (int i = 0; i < token.Length; )
        {
            int start = i;
            while (i < token.Length && char.IsAsciiDigit(token[i]))
                i++;
            if (
                !uint.TryParse(
                    token.AsSpan(start, i - start),
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out uint value
                )
            )
                throw new FormatException("Invalid time interval.");
            uint factor =
                i == token.Length
                    ? 1u
                    : char.ToLowerInvariant(token[i++]) switch
                    {
                        'w' => 604800u,
                        'd' => 86400u,
                        'h' => 3600u,
                        'm' => 60u,
                        's' => 1u,
                        _ => throw new FormatException("Invalid time unit."),
                    };
            sum = checked(sum + value * factor);
        }
        return sum;
    }

    /// <summary>Recognizes a DNS mnemonic or the RFC 3597 TYPE number form.</summary>
    public static DnsResourceRecordTypeEnum Type(string token)
    {
        if (
            token.StartsWith("TYPE", StringComparison.OrdinalIgnoreCase)
            && ushort.TryParse(
                token.AsSpan(4),
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out ushort number
            )
        )
            return (DnsResourceRecordTypeEnum)number;
        if (
            System.Enum.TryParse(token, true, out DnsResourceRecordTypeEnum type)
            && token.Equals(type.ToString(), StringComparison.OrdinalIgnoreCase)
            && System.Enum.IsDefined(type)
        )
            return type;
        throw new FormatException("Expected a DNS record type. Only class IN is supported.");
    }

    /// <summary>Formats known and private record types for a master file.</summary>
    public static string TypeName(DnsResourceRecordTypeEnum type) =>
        System.Enum.IsDefined(type) ? type.ToString().ToUpperInvariant() : $"TYPE{(ushort)type}";
}
