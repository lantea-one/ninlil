using System.Net;
using System.Net.Sockets;
using Ninlil.Dns.Common.Wire;

// Define our namespace.
namespace Ninlil.Dns.Server.HostsFiles;

/// <summary>Parses the address and names in a hosts file for the DNS lookup table.</summary>
public static class HostsFileParser
{
    /// <summary>Reads valid host names in file order and counts each malformed line once.</summary>
    /// <param name="reader">The bounded file input supplied by the loader.</param>
    /// <param name="maxEntries">The maximum number of address and name pairs to retain.</param>
    public static HostsFileParseResult Parse(TextReader reader, int maxEntries)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentOutOfRangeException.ThrowIfNegative(maxEntries);
        List<HostsFileEntry> entries = [];
        int invalidLines = 0;
        while (reader.ReadLine() is { } line)
        {
            ReadOnlySpan<char> remaining = line.AsSpan();
            int comment = remaining.IndexOf('#');
            if (comment >= 0)
                remaining = remaining[..comment];

            ReadOnlySpan<char> addressToken = ReadToken(ref remaining);
            if (addressToken.IsEmpty)
                continue;
            if (!TryParseAddress(addressToken, out IPAddress address))
            {
                invalidLines++;
                continue;
            }

            ReadOnlySpan<char> nameToken = ReadToken(ref remaining);
            bool invalid = nameToken.IsEmpty;
            while (!nameToken.IsEmpty)
            {
                if (TryParseName(nameToken, out DnsName name))
                {
                    if (entries.Count == maxEntries)
                        return new(entries.AsReadOnly(), invalidLines + (invalid ? 1 : 0), true);

                    entries.Add(new(address, name) { IsBareName = !nameToken.Contains('.') });
                }
                else
                    invalid = true;

                nameToken = ReadToken(ref remaining);
            }
            if (invalid)
                invalidLines++;
        }

        return new(entries.AsReadOnly(), invalidLines, false);
    }

    /// <summary>Checks whether a name uses the DNS host name syntax.</summary>
    public static bool IsValidName(string name) => TryParseName(name.AsSpan(), out _);

    private static ReadOnlySpan<char> ReadToken(ref ReadOnlySpan<char> remaining)
    {
        remaining = remaining.TrimStart();
        int length = 0;
        while (length < remaining.Length && !char.IsWhiteSpace(remaining[length]))
            length++;
        ReadOnlySpan<char> token = remaining[..length];
        remaining = remaining[length..];
        return token;
    }

    private static bool TryParseAddress(ReadOnlySpan<char> token, out IPAddress address)
    {
        address = null;
        if (token.Contains('%') || token.Contains('[') || !IPAddress.TryParse(token, out address))
            return false;

        // IPAddress also accepts shortened, octal and integer IPv4 forms. Hosts files
        // take dotted decimal IPv4 or an IPv6 literal without a local interface identifier.
        return address.AddressFamily != AddressFamily.InterNetwork
            || token.SequenceEqual(address.ToString());
    }

    private static bool TryParseName(ReadOnlySpan<char> token, out DnsName name)
    {
        name = null;
        if (token.IsEmpty || token.Length >= DnsName.MaximumWireLength)
            return false;

        // RFC 1123 section 2.1 allows a digit at the start of a label. DnsName also
        // accepts general wire labels, so enforce the host name character rules here.
        ReadOnlySpan<char> labels = token[^1] == '.' ? token[..^1] : token;
        if (labels.IsEmpty)
            return false;

        while (!labels.IsEmpty)
        {
            int delimiter = labels.IndexOf('.');
            ReadOnlySpan<char> label = delimiter < 0 ? labels : labels[..delimiter];
            if (
                label.IsEmpty
                || !char.IsAsciiLetterOrDigit(label[0])
                || !char.IsAsciiLetterOrDigit(label[^1])
            )
                return false;
            foreach (char c in label)
                if (!char.IsAsciiLetterOrDigit(c) && c != '-')
                    return false;
            if (delimiter < 0)
                break;
            labels = labels[(delimiter + 1)..];
            if (labels.IsEmpty)
                return false;
        }

        return DnsName.TryParse(token.ToString(), out name);
    }
}

/// <summary>Entries in file order and diagnostics that do not expose rejected input.</summary>
/// <param name="Entries">The valid address and name pairs in input order.</param>
/// <param name="InvalidLines">The number of lines with invalid data.</param>
/// <param name="Truncated">Whether the entry cap prevents another entry from being added.</param>
public sealed record HostsFileParseResult(
    IReadOnlyList<HostsFileEntry> Entries,
    int InvalidLines,
    bool Truncated
);
