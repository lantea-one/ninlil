using Ninlil.Common.Serializer;

// Define our namespace.
namespace Ninlil.Common.Serializer.Tests;

/// <summary>
///     These tests cover the <see cref="XmlSerializer" /> static wrapper: round trips, null and
///     malformed input, indented output, namespaces and the reader and writer settings.
/// </summary>
public class XmlSerializerTests
{
    /// <summary>
    ///     Provides a public root model that the framework XML serializer can construct and write.
    /// </summary>
    public class Simple
    {
        /// <summary>
        ///     Holds the text checked inside the serialized property element.
        /// </summary>
        public string Value { get; set; }
    }

    /// <summary>
    ///     Checks that the property survives the default XML read and write paths.
    /// </summary>
    [Fact]
    public void Serialize_Deserialize_RoundTrips()
    {
        var payload = new Simple { Value = "hello" };

        string xml = XmlSerializer.Serialize(payload);
        Simple result = XmlSerializer.Deserialize<Simple>(xml);

        Assert.Equal("hello", result.Value);
    }

    /// <summary>
    ///     Distinguishes an absent payload from an XML document produced by compact serialization.
    /// </summary>
    [Fact]
    public void Serialize_NullPayload_ReturnsNull()
    {
        Assert.Null(XmlSerializer.Serialize((object)null));
    }

    /// <summary>
    ///     Keeps null payload handling the same when pretty output is requested.
    /// </summary>
    [Fact]
    public void SerializePretty_NullPayload_ReturnsNull()
    {
        Assert.Null(XmlSerializer.SerializePretty((object)null));
    }

    /// <summary>
    ///     Checks that the Type-based overload treats null and empty XML as absent values.
    /// </summary>
    [Fact]
    public void Deserialize_NullOrEmptyXml_ReturnsNull()
    {
        Assert.Null(XmlSerializer.Deserialize(typeof(Simple), null));
        Assert.Null(XmlSerializer.Deserialize(typeof(Simple), ""));
    }

    /// <summary>
    ///     Checks that pretty mode writes line breaks while default output stays on one line.
    /// </summary>
    [Fact]
    public void SerializePretty_ProducesIndentedOutput()
    {
        string compact = XmlSerializer.Serialize(new Simple { Value = "x" });
        string pretty = XmlSerializer.SerializePretty(new Simple { Value = "x" });

        Assert.DoesNotContain("\n", compact);
        Assert.Contains("\n", pretty);
    }

    /// <summary>
    ///     Requires both the failure flag and a null result when XML parsing fails.
    /// </summary>
    [Fact]
    public void TryDeserialize_MalformedXml_ReturnsFalse()
    {
        bool success = XmlSerializer.TryDeserialize("not xml", out Simple result);

        Assert.False(success);
        Assert.Null(result);
    }

    /// <summary>
    ///     Checks that a successful try-write supplies the property element as well as its flag.
    /// </summary>
    [Fact]
    public void TrySerialize_ValidPayload_ReturnsTrue()
    {
        bool success = XmlSerializer.TrySerialize(new Simple { Value = "x" }, out string xml);

        Assert.True(success);
        Assert.Contains("<Value>x</Value>", xml);
    }

    /// <summary>
    ///     Checks that the pretty override produces writer settings with indentation enabled.
    /// </summary>
    [Fact]
    public void GetWriterOptions_PrettyOverride_SetsIndent()
    {
        var options = XmlSerializer.GetWriterOptions(pretty: true);

        Assert.True(options.Indent);
    }

    /// <summary>
    ///     Checks that default reads reuse the configured deserializer settings instance.
    /// </summary>
    [Fact]
    public void GetReaderOptions_NoOverride_ReturnsLibraryDefault()
    {
        var options = XmlSerializer.GetReaderOptions();

        Assert.Same(XmlSerializer.DeserializerOptions, options);
    }
}
