using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Text;

// Define our namespace.
namespace Ninlil.Dns.Identity.Ldap;

/// <summary>Encodes the bind and base search and reads their bounded LDAPv3 responses for <see cref="LdapDirectoryClient"/>.</summary>
internal static class LdapWire
{
    private const int MaxMessageBytes = 256 * 1024;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly Asn1Tag SimplePassword = new(TagClass.ContextSpecific, 0);

    private static Asn1Tag Application(int number) => new(TagClass.Application, number, true);

    // LDAP encodes scope, alias dereferencing and result codes as ENUMERATED (RFC 4511 §4).
    private enum LdapValue
    {
        Zero = 0,
    }

    internal static byte[] BindRequest(string dn, string password)
    {
        AsnWriter writer = new(AsnEncodingRules.BER);
        using (writer.PushSequence())
        {
            writer.WriteInteger(1);
            using (writer.PushSequence(Application(0)))
            {
                writer.WriteInteger(3);
                writer.WriteOctetString(Utf8.GetBytes(dn));
                byte[] secret = Utf8.GetBytes(password);
                try
                {
                    writer.WriteOctetString(secret, SimplePassword);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(secret);
                }
            }
        }
        byte[] request = writer.Encode();
        writer.Reset();
        return request;
    }

    internal static byte[] SearchRequest(string dn)
    {
        AsnWriter writer = new(AsnEncodingRules.BER);
        using (writer.PushSequence())
        {
            writer.WriteInteger(2);
            using (writer.PushSequence(Application(3)))
            {
                writer.WriteOctetString(Utf8.GetBytes(dn));
                // RFC 4511 §4.5.1.2 restricts baseObject searches to the named entry.
                writer.WriteEnumeratedValue(LdapValue.Zero);
                writer.WriteEnumeratedValue(LdapValue.Zero);
                writer.WriteInteger(1);
                writer.WriteInteger(5);
                writer.WriteBoolean(false);
                writer.WriteOctetString("objectClass"u8, new Asn1Tag(TagClass.ContextSpecific, 7));
                using (writer.PushSequence())
                    foreach (string attribute in new[] { "entryUUID", "objectGUID", "memberOf" })
                        writer.WriteOctetString(Utf8.GetBytes(attribute));
            }
        }
        return writer.Encode();
    }

    internal static async Task<AsnReader> ReadMessageAsync(
        Stream stream,
        int id,
        CancellationToken stoppingToken
    )
    {
        byte[] header = new byte[4];
        await stream.ReadExactlyAsync(header.AsMemory(0, 2), stoppingToken);
        if (header[0] != 0x30)
            throw new InvalidDataException();
        int length = header[1];
        if (length >= 128)
        {
            // LDAP permits definite BER lengths only (RFC 4511 §5.1).
            int octets = length & 127;
            if (octets is < 1 or > 4)
                throw new InvalidDataException();
            await stream.ReadExactlyAsync(header.AsMemory(0, octets), stoppingToken);
            length = 0;
            foreach (byte value in header.Take(octets))
            {
                length = length * 256 + value;
                if (length > MaxMessageBytes)
                    throw new InvalidDataException();
            }
        }
        byte[] body = new byte[length];
        await stream.ReadExactlyAsync(body, stoppingToken);
        AsnReader message = new(body, AsnEncodingRules.BER);
        if (message.ReadInteger() != id)
            throw new InvalidDataException();

        // A search reference, unsolicited notification or extra result is not a complete
        // answer to the one base search. No credentials or queries are forwarded elsewhere.
        AsnReader operation = new(message.ReadEncodedValue(), AsnEncodingRules.BER);
        if (message.HasData)
        {
            // RFC 4511 §4.1.11 requires clients to ignore response control criticality.
            AsnReader controls = Sequence(message, new Asn1Tag(TagClass.ContextSpecific, 0, true));
            while (controls.HasData)
            {
                AsnReader control = Sequence(controls);
                ReadBytes(control);
                if (control.HasData && control.PeekTag().HasSameClassAndValue(Asn1Tag.Boolean))
                    control.ReadBoolean();
                if (control.HasData)
                    ReadBytes(control);
                control.ThrowIfNotEmpty();
            }
        }
        message.ThrowIfNotEmpty();
        return operation;
    }

    internal static void ReadSuccess(AsnReader operation, int tag)
    {
        AsnReader result = Sequence(operation, Application(tag));
        operation.ThrowIfNotEmpty();
        if (result.ReadEnumeratedValue<LdapValue>() != LdapValue.Zero)
            throw new InvalidDataException();
        ReadBytes(result);
        ReadBytes(result);
        result.ThrowIfNotEmpty();
    }

    internal static LdapDirectoryEntry ReadEntry(AsnReader operation, string dn)
    {
        AsnReader entry = Sequence(operation, Application(4));
        operation.ThrowIfNotEmpty();
        if (
            !string.Equals(
                Utf8.GetString(ReadBytes(entry).Span),
                dn,
                StringComparison.OrdinalIgnoreCase
            )
        )
            throw new InvalidDataException();
        AsnReader attributes = Sequence(entry);
        entry.ThrowIfNotEmpty();
        Guid? id = null;
        List<string> groups = [];
        HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
        while (attributes.HasData)
        {
            AsnReader attribute = Sequence(attributes);
            string name = Utf8.GetString(ReadBytes(attribute).Span);
            if (!names.Add(name))
                throw new InvalidDataException();
            RequireDefiniteLength(attribute);
            AsnReader values = attribute.ReadSetOf(true);
            attribute.ThrowIfNotEmpty();
            if (name.Equals("memberOf", StringComparison.OrdinalIgnoreCase))
            {
                while (values.HasData)
                {
                    if (groups.Count >= 4096)
                        throw new InvalidDataException();
                    groups.Add(Utf8.GetString(ReadBytes(values).Span));
                }
            }
            else if (
                name.Equals("entryUUID", StringComparison.OrdinalIgnoreCase)
                || name.Equals("objectGUID", StringComparison.OrdinalIgnoreCase)
            )
            {
                ReadOnlyMemory<byte> value = ReadBytes(values);
                Guid candidate;
                if (name.Equals("objectGUID", StringComparison.OrdinalIgnoreCase))
                {
                    if (value.Length != 16)
                        throw new InvalidDataException();
                    candidate = new Guid(value.Span);
                }
                else if (!Guid.TryParseExact(Utf8.GetString(value.Span), "D", out candidate))
                    throw new InvalidDataException();

                values.ThrowIfNotEmpty();
                if (candidate == Guid.Empty || (id.HasValue && id.Value != candidate))
                    throw new InvalidDataException();
                id = candidate;
            }
            else
                throw new InvalidDataException();
        }
        return id.HasValue
            ? new LdapDirectoryEntry(id.Value, groups)
            : throw new InvalidDataException();
    }

    private static AsnReader Sequence(AsnReader reader, Asn1Tag? tag = null)
    {
        RequireDefiniteLength(reader);
        return reader.ReadSequence(tag);
    }

    private static void RequireDefiniteLength(AsnReader reader)
    {
        // Every constructed tag in the bind and search grammars fits in one tag octet.
        if (reader.PeekEncodedValue().Span[1] == 0x80)
            throw new InvalidDataException();
    }

    private static ReadOnlyMemory<byte> ReadBytes(AsnReader reader)
    {
        if (!reader.TryReadPrimitiveOctetString(out ReadOnlyMemory<byte> value))
            throw new InvalidDataException();
        return value;
    }
}
