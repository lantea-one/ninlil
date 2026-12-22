using System.Text.Json;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Exceptions;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Server.Authoritative.Cache;
using Ninlil.Dns.Server.Authoritative.Journal;
using Xunit;

// Define our namespace.
namespace Ninlil.Dns.Server.Authoritative.Tests.Journal;

/// <summary>
///     This class tests <see cref="RecordDataValidator" /> directly: which record types and
///     <c>data</c> shapes <c>RecordsController</c> accepts, and the
///     <see cref="Ninlil.Dns.Common.Exceptions.ValidationException" /> it throws otherwise.
/// </summary>
public sealed class RecordDataValidatorTests
{
    /// <summary>Checks that a well-formed TKEY exchange cannot enter or leave the zone through a transfer.</summary>
    [Fact]
    public void RecordEntityCodec_ForTkey_KeepsKeyMaterialOutOfZoneData()
    {
        DnsName name = DnsName.Parse("key.example.");
        DnsResourceRecord exchange = new(
            name,
            DnsResourceRecordTypeEnum.TKey,
            DnsClassEnum.Any,
            0,
            Convert.FromHexString("086773732D74736967000000000000000000000300000001AA0000")
        );

        Assert.Null(RecordEntityCodec.FromWireRecord(exchange, Guid.NewGuid()));
        RecordEntity stored = new() { Type = DnsResourceRecordTypeEnum.TKey, DataJson = "{}" };
        Assert.Null(RecordEntityCodec.DecodeTypedData(stored));
        Assert.Null(RecordEntityCodec.ToWireRecord(stored, name));
    }

    /// <summary>
    ///     Serializes valid address data with the canonical property casing and preserves its
    ///     value.
    /// </summary>
    [Fact]
    public void EncodeDataOrThrow_WithDataMatchingItsDeclaredType_ReturnsCanonicalPascalCaseJson()
    {
        JsonElement data = JsonDocument.Parse("""{"address":"203.0.113.5"}""").RootElement;

        string dataJson = RecordDataValidator.EncodeDataOrThrow(DnsResourceRecordTypeEnum.A, data);

        Assert.Contains("\"Address\"", dataJson, StringComparison.Ordinal);
        Assert.Contains("203.0.113.5", dataJson, StringComparison.Ordinal);
    }

    /// <summary>Reports the offending required field for missing or unparsable values.</summary>
    [Theory]
    [InlineData(DnsResourceRecordTypeEnum.A, """{"address":"not-an-ip"}""", "address")]
    [InlineData(DnsResourceRecordTypeEnum.A, """{"addr":"203.0.113.5"}""", "address")]
    [InlineData(DnsResourceRecordTypeEnum.Aaaa, """{"address":"203.0.113.5x"}""", "address")]
    [InlineData(DnsResourceRecordTypeEnum.Txt, """{"text":"hello"}""", "values")]
    [InlineData(DnsResourceRecordTypeEnum.Txt, """{"values":null}""", "values")]
    [InlineData(DnsResourceRecordTypeEnum.Cname, "{}", "target")]
    [InlineData(DnsResourceRecordTypeEnum.MX, """{"preference":10}""", "exchange")]
    [InlineData(DnsResourceRecordTypeEnum.Srv, """{"priority":1,"weight":1,"port":80}""", "target")]
    [InlineData(DnsResourceRecordTypeEnum.Caa, """{"isCritical":false,"tag":"issue"}""", "value")]
    public void EncodeDataOrThrow_WithARequiredFieldMissingOrUnparsable_ThrowsAndNamesTheField(
        DnsResourceRecordTypeEnum type,
        string json,
        string field
    )
    {
        JsonElement data = JsonDocument.Parse(json).RootElement;

        ValidationException exception = Assert.Throws<ValidationException>(() =>
            RecordDataValidator.EncodeDataOrThrow(type, data)
        );

        Assert.Contains($"'{field}'", exception.Message, StringComparison.Ordinal);
    }

    /// <summary>Treats absent record data as a validation error for the data field.</summary>
    [Fact]
    public void EncodeDataOrThrow_WithNoDataAtAll_ThrowsValidationException()
    {
        JsonElement undefined = default;

        ValidationException exception = Assert.Throws<ValidationException>(() =>
            RecordDataValidator.EncodeDataOrThrow(DnsResourceRecordTypeEnum.A, undefined)
        );

        Assert.Equal("'data' is required.", exception.Message);
    }

    /// <summary>Checks that message metadata cannot be saved as zone records through the API.</summary>
    [Theory]
    [InlineData(DnsResourceRecordTypeEnum.Opt)]
    [InlineData(DnsResourceRecordTypeEnum.TKey)]
    public void EncodeDataOrThrow_ForAMetaRecord_RefusesStorage(DnsResourceRecordTypeEnum type)
    {
        JsonElement data = JsonDocument.Parse("{}").RootElement;
        ValidationException exception = Assert.Throws<ValidationException>(() =>
            RecordDataValidator.EncodeDataOrThrow(type, data)
        );

        Assert.Contains(
            "is not supported for storage",
            exception.Message,
            StringComparison.Ordinal
        );
    }

    /// <summary>
    ///     Identifies the declared record type in the validation error for malformed JSON.
    /// </summary>
    [Fact]
    public void EncodeDataFromJsonOrThrow_WithMalformedJson_ThrowsValidationExceptionNamingTheType()
    {
        ValidationException exception = Assert.Throws<ValidationException>(() =>
            RecordDataValidator.EncodeDataFromJsonOrThrow(
                DnsResourceRecordTypeEnum.A,
                "{ this is not valid json"
            )
        );

        Assert.Contains(
            "does not match the shape a 'A' record expects",
            exception.Message,
            StringComparison.Ordinal
        );
    }

    /// <summary>Rejects JSON null as absent record content.</summary>
    [Fact]
    public void EncodeDataFromJsonOrThrow_WithTheJsonNullLiteral_ThrowsValidationException()
    {
        ValidationException exception = Assert.Throws<ValidationException>(() =>
            RecordDataValidator.EncodeDataFromJsonOrThrow(DnsResourceRecordTypeEnum.A, "null")
        );

        Assert.Contains(
            "does not match the shape a 'A' record expects",
            exception.Message,
            StringComparison.Ordinal
        );
    }

    /// <summary>
    ///     Accepts canonical JSON and preserves the target domain through validation.
    /// </summary>
    [Fact]
    public void EncodeDataFromJsonOrThrow_WithAlreadyCanonicalPascalCaseJson_RoundTripsCorrectly()
    {
        string dataJson = RecordDataValidator.EncodeDataFromJsonOrThrow(
            DnsResourceRecordTypeEnum.Cname,
            """{"Target":"target.example.com"}"""
        );

        Assert.Contains("target.example.com", dataJson, StringComparison.Ordinal);
    }

    /// <summary>
    ///     Refuses a record whose DNS name cannot be parsed before accepting it for persistence.
    /// </summary>
    [Theory]
    [InlineData("""{"target":"a..b."}""")]
    [InlineData(
        """{"target":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa.example."}"""
    )]
    public void EncodeDataFromJsonOrThrow_WithAMalformedDnsName_ThrowsValidationException(
        string json
    )
    {
        Assert.Throws<ValidationException>(() =>
            RecordDataValidator.EncodeDataFromJsonOrThrow(DnsResourceRecordTypeEnum.Cname, json)
        );
    }

    /// <summary>
    ///     This method builds the JSON of an APL record from (family, prefix length, base64 part)
    ///     triples, as the REST API receives it (a byte array is base64 text).
    /// </summary>
    private static string AplJson(params (int Family, int Prefix, string PartBase64)[] items) =>
        "{\"items\":["
        + string.Join(
            ",",
            items.Select(item =>
                $"{{\"addressFamily\":{item.Family},\"prefixLength\":{item.Prefix},\"negated\":false,\"addressFamilyDependentPart\":\"{item.PartBase64}\"}}"
            )
        )
        + "]}";

    /// <summary>
    ///     Reports the first APL item when it stores a redundant trailing zero octet.
    /// </summary>
    [Fact]
    public void EncodeDataFromJsonOrThrow_WithAnAplPartThatEndsInAZeroOctet_NamesTheItem()
    {
        // 0A 00 00 is 10.0.0.0/24 padded: RFC 3123 Section 4 forbids the trailing zero octets.
        ValidationException exception = Assert.Throws<ValidationException>(() =>
            RecordDataValidator.EncodeDataFromJsonOrThrow(
                DnsResourceRecordTypeEnum.Apl,
                AplJson((1, 24, "CgAA"))
            )
        );

        Assert.Contains("APL item 1", exception.Message, StringComparison.Ordinal);
    }

    /// <summary>
    ///     Accepts already canonical address bytes and retains the item list in storage JSON.
    /// </summary>
    [Fact]
    public void EncodeDataFromJsonOrThrow_WithACanonicalAplPart_IsAccepted()
    {
        // 0A is 10.0.0.0/24 with its trailing zero octets dropped.
        string dataJson = RecordDataValidator.EncodeDataFromJsonOrThrow(
            DnsResourceRecordTypeEnum.Apl,
            AplJson((1, 24, "Cg=="))
        );

        Assert.Contains("\"Items\"", dataJson, StringComparison.Ordinal);
    }

    /// <summary>
    ///     Allows a zero-length address part for a prefix that has no significant address octets.
    /// </summary>
    [Fact]
    public void EncodeDataFromJsonOrThrow_WithAnEmptyAplPart_IsAccepted()
    {
        // 0.0.0.0/0 has no significant octet at all.
        RecordDataValidator.EncodeDataFromJsonOrThrow(
            DnsResourceRecordTypeEnum.Apl,
            AplJson((1, 0, ""))
        );
    }

    /// <summary>Reports the APL item when IPv6 address bytes exceed the family width.</summary>
    [Fact]
    public void EncodeDataFromJsonOrThrow_WithAnIpv6AplPartLongerThanSixteenOctets_IsRefused()
    {
        // 17 octets of 0x01.
        string part = Convert.ToBase64String(Enumerable.Repeat((byte)1, 17).ToArray());

        ValidationException exception = Assert.Throws<ValidationException>(() =>
            RecordDataValidator.EncodeDataFromJsonOrThrow(
                DnsResourceRecordTypeEnum.Apl,
                AplJson((2, 128, part))
            )
        );

        Assert.Contains("APL item 1", exception.Message, StringComparison.Ordinal);
    }

    /// <summary>
    ///     Rejects an IPv4 APL prefix that has more bits than the address family allows.
    /// </summary>
    [Fact]
    public void EncodeDataFromJsonOrThrow_WithAnIpv4AplPrefixLongerThanThirtyTwoBits_IsRefused()
    {
        Assert.Throws<ValidationException>(() =>
            RecordDataValidator.EncodeDataFromJsonOrThrow(
                DnsResourceRecordTypeEnum.Apl,
                AplJson((1, 33, "Cg=="))
            )
        );
    }

    /// <summary>
    ///     Leaves unrecognized APL families outside the IPv4 and IPv6 validation rules.
    /// </summary>
    [Fact]
    public void EncodeDataFromJsonOrThrow_WithAnAplItemOfAnotherFamily_PassesUnchecked()
    {
        // Family 3 is unknown to this rule, so its bytes are not judged.
        RecordDataValidator.EncodeDataFromJsonOrThrow(
            DnsResourceRecordTypeEnum.Apl,
            AplJson((3, 8, "AA=="))
        );
    }

    /// <summary>Reports the second item's position when only that APL entry is invalid.</summary>
    [Fact]
    public void EncodeDataFromJsonOrThrow_WithABadSecondAplItem_NamesItemTwo()
    {
        ValidationException exception = Assert.Throws<ValidationException>(() =>
            RecordDataValidator.EncodeDataFromJsonOrThrow(
                DnsResourceRecordTypeEnum.Apl,
                AplJson((1, 24, "Cg=="), (1, 24, "CgAA"))
            )
        );

        Assert.Contains("APL item 2", exception.Message, StringComparison.Ordinal);
    }
}
