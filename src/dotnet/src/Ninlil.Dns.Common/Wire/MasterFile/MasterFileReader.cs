using System.Globalization;
using System.Text;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire.Records;

// Define our namespace.
namespace Ninlil.Dns.Common.Wire.MasterFile;

/// <summary>A syntax or data error located at the first physical line of a logical record.</summary>
/// <param name="Line">One-based line number in the supplied text.</param>
/// <param name="Message">Reason the reader cannot use this entry.</param>
public sealed record MasterFileError(int Line, string Message);

/// <summary>Parsed wire records and diagnostics. An importer must reject the entire input if any errors occur.</summary>
/// <param name="Origin">The supplied zone apex or the first origin directive.</param>
/// <param name="Records">Successfully parsed records in file order.</param>
/// <param name="Errors">Bounded list of errors, in file order.</param>
public sealed record MasterFileReadResult(
    DnsName Origin,
    IReadOnlyList<DnsResourceRecord> Records,
    IReadOnlyList<MasterFileError> Errors
)
{
    /// <summary>First physical line of each successful record, in the same order as Records.</summary>
    public IReadOnlyList<int> RecordLines { get; init; } = [];
}

/// <summary>Reads a bounded, self-contained DNS master file without resolving external references.</summary>
public static class MasterFileReader
{
    /// <summary>Maximum UTF-8 file size, also applied by the import API.</summary>
    public const int MaximumBytes = 4 * 1024 * 1024;

    /// <summary>Maximum number of physical lines including comments and continuations.</summary>
    public const int MaximumLines = 100_000;

    /// <summary>Reads records in file order. A supplied origin fixes the zone apex while directives move the current origin.</summary>
    public static MasterFileReadResult Read(string text, DnsName origin = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length > MaximumBytes || Encoding.UTF8.GetByteCount(text) > MaximumBytes)
            return new(origin, [], [new(1, "A zone file cannot exceed 4 MiB.")]);

        List<DnsResourceRecord> records = [];
        List<int> recordLines = [];
        List<MasterFileError> errors = [];
        DnsName apex = origin,
            owner = null;
        uint? defaultTtl = null,
            previousTtl = null;
        using var reader = new StringReader(text.TrimStart('\uFEFF'));
        List<string> fields = [];
        var token = new StringBuilder();
        int depth = 0,
            number = 0,
            start = 1;
        bool omitted = false;
        while (reader.ReadLine() is string line)
        {
            if (++number > MaximumLines)
            {
                errors.Add(new(number, "A zone file cannot exceed 100000 lines."));
                break;
            }
            if (depth == 0)
            {
                start = number;
                omitted = line.Length != 0 && char.IsWhiteSpace(line[0]);
            }
            try
            {
                MasterFileText.Split(line, fields, token, ref depth);
                if (depth != 0 || fields.Count == 0)
                    continue;
                if (fields[0].StartsWith('$'))
                {
                    switch (fields[0].ToUpperInvariant())
                    {
                        case "$ORIGIN" when fields.Count == 2:
                            origin = MasterFileText.Name(fields[1], origin ?? DnsName.Root);
                            apex ??= origin;
                            break;
                        case "$TTL" when fields.Count == 2:
                            defaultTtl = MasterFileText.Time(fields[1]);
                            break;
                        case "$INCLUDE":
                            throw new FormatException(
                                "$INCLUDE is not allowed. Supply a self-contained master file."
                            );
                        default:
                            throw new FormatException(
                                "Unknown or malformed master-file directive."
                            );
                    }
                }
                else
                {
                    int i = 0;
                    DnsName name = omitted
                        ? owner ?? throw new FormatException("No previous owner to reuse.")
                        : MasterFileText.Name(fields[i++], origin);
                    uint? ttl = null;
                    bool haveClass = false;
                    while (i < fields.Count)
                    {
                        string field = fields[i];
                        if (!haveClass && field.Equals("IN", StringComparison.OrdinalIgnoreCase))
                            haveClass = true;
                        else if (ttl is null && char.IsAsciiDigit(field[0]))
                            ttl = MasterFileText.Time(field);
                        else
                            break;
                        i++;
                    }
                    if (i >= fields.Count)
                        throw new FormatException("Missing record type.");
                    var type = MasterFileText.Type(fields[i++]);
                    byte[] data = ParseData(type, fields.GetRange(i, fields.Count - i), origin);
                    if (data.Length > ushort.MaxValue)
                        throw new FormatException("RDATA cannot exceed 65535 octets.");
                    // RFC 2308 §4 gives the directive priority over the previous
                    // record's TTL. A file without either uses one hour.
                    uint seconds = ttl ?? defaultTtl ?? previousTtl ?? 3600;
                    records.Add(new(name, type, DnsClassEnum.Internet, seconds, data));
                    recordLines.Add(start);
                    previousTtl = seconds;
                    owner = name;
                }
            }
            catch (Exception ex) when (IsDataError(ex))
            {
                string message =
                    ex is FormatException && ex.Message.Length <= 256
                        ? ex.Message
                        : "Invalid record fields or data outside the supported range.";
                errors.Add(new(start, message));
                if (errors.Count >= 100)
                    break;
                depth = 0;
                token.Clear();
            }
            finally
            {
                if (depth == 0)
                    fields.Clear();
            }
        }
        if (depth != 0)
            errors.Add(new(start, "Missing closing parenthesis."));
        return new(apex, records, errors) { RecordLines = recordLines };
    }

    internal static bool IsDataError(Exception ex) =>
        ex
            is FormatException
                or ArgumentException
                or OverflowException
                or InvalidOperationException
                or InvalidDataException
                or NotSupportedException;

    private static byte[] ParseData(
        DnsResourceRecordTypeEnum type,
        IReadOnlyList<string> fields,
        DnsName origin
    )
    {
        // RFC 3597 §5 permits generic data even for a type with a native codec.
        if (fields.Count > 0 && fields[0] == @"\#")
        {
            if (
                fields.Count < 2
                || !ushort.TryParse(
                    fields[1],
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out ushort length
                )
                || fields.Skip(2).Any(part => part.Length % 2 != 0)
            )
                throw new FormatException("Expected a byte count and pairs of hexadecimal digits.");
            string hex = string.Concat(fields.Skip(2));
            if (hex.Length != length * 2)
                throw new FormatException("The RDATA length does not match its byte count.");
            return Convert.FromHexString(hex);
        }
        if (!DnsRecordDataCodecRegistry.TryGetPresentationCodec(type, out var codec))
            throw new FormatException(@"This type requires generic \# length hex data.");
        return DnsRecordDataCodecRegistry.Encode(type, codec.Parse(fields, origin));
    }
}
