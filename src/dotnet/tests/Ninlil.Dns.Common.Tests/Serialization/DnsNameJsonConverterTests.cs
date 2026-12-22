using System.Text.Json;
using Ninlil.Dns.Common.Serialization;
using Ninlil.Dns.Common.Wire;

// Define our namespace.
namespace Ninlil.Dns.Common.Tests.Serialization;

/// <summary>
///     This class tests <see cref="DnsNameJsonConverter" /> on in-memory JSON: valid names
///     round-trip, and a malformed name or a non-string token throws <see cref="JsonException" />
///     instead of reading as null.
/// </summary>
public class DnsNameJsonConverterTests
{
    private static readonly JsonSerializerOptions Options = new()
    {
        Converters = { new DnsNameJsonConverter() },
    };

    /// <summary>Carries the parser's empty-label diagnostic through deserialization.</summary>
    [Theory]
    [InlineData("a..b.")]
    [InlineData(".a.")]
    public void Read_WithAnEmptyLabel_ThrowsJsonExceptionWithTheParseError(string name)
    {
        AssertRejected(name);
    }

    /// <summary>
    ///     Keeps the parser's label-width diagnostic when a label exceeds the 63-octet limit.
    /// </summary>
    [Fact]
    public void Read_WithA64OctetLabel_ThrowsJsonExceptionWithTheParseError()
    {
        AssertRejected($"{new string('a', 64)}.example.");
    }

    /// <summary>
    ///     Keeps the parser's name-width diagnostic when the full wire form exceeds 255 octets.
    /// </summary>
    [Fact]
    public void Read_WithANameOver255Octets_ThrowsJsonExceptionWithTheParseError()
    {
        AssertRejected(string.Join('.', Enumerable.Repeat(new string('a', 62), 5)) + ".");
    }

    /// <summary>
    ///     Rejects a numeric token with a JSON string diagnostic without attempting DNS name
    ///     parsing.
    /// </summary>
    [Fact]
    public void Read_WithANumberToken_ThrowsJsonException()
    {
        JsonException exception = Assert.Throws<JsonException>(() =>
            JsonSerializer.Deserialize<DnsName>("12", Options)
        );

        Assert.Equal("A DNS name must be a JSON string.", exception.Message);
    }

    /// <summary>
    ///     Checks both the parsed DNS name and the subsequent serialized string for accepted
    ///     presentation forms.
    /// </summary>
    [Theory]
    [InlineData("www.example.")]
    [InlineData(".")]
    [InlineData("a\\.b.example.")]
    [InlineData("a\\032b.example.")]
    public void ReadThenWrite_WithAValidName_RoundTrips(string presentation)
    {
        DnsName parsed = DnsName.Parse(presentation);
        string json = JsonSerializer.Serialize(parsed, Options);

        DnsName read = JsonSerializer.Deserialize<DnsName>(json, Options);

        Assert.Equal(parsed.ToString(), read.ToString());
        Assert.Equal(json, JsonSerializer.Serialize(read, Options));
    }

    /// <summary>Preserves an absent name as null during JSON deserialization.</summary>
    [Fact]
    public void Read_WithJsonNull_ReturnsNull()
    {
        Assert.Null(JsonSerializer.Deserialize<DnsName>("null", Options));
    }

    private static void AssertRejected(string presentation)
    {
        Assert.False(DnsName.TryParse(presentation, out _, out string error));

        JsonException exception = Assert.Throws<JsonException>(() =>
            JsonSerializer.Deserialize<DnsName>(JsonSerializer.Serialize(presentation), Options)
        );

        Assert.Equal(error, exception.Message);
    }
}
