using System.Text.Json.Serialization;
using Ninlil.Common.Serializer.Enum;
using Ninlil.Common.Serializer.Service;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using YamlDotNet.Serialization;

// Define our namespace.
namespace Ninlil.Common.Serializer.Tests.Service;

/// <summary>
///     These tests cover <see cref="SerializerService" />: format dispatch for JSON, XML and YAML
///     and converter registration. <see cref="SerializerService.AddConverter{TConverter}" /> must
///     test <c>typeof(JsonConverter).IsAssignableFrom(typeof(TConverter))</c> (base first); the
///     reverse direction is false for every converter and would reject valid ones.
/// </summary>
public class SerializerServiceTests
{
    /// <summary>
    ///     A minimal JSON converter type, used to check that <c>AddConverter&lt;TConverter&gt;()</c>
    ///     accepts a valid JSON converter.
    /// </summary>
    private class TestJsonConverter : JsonConverter<int>
    {
        /// <summary>
        ///     Reads an integer directly from the JSON number token.
        /// </summary>
        public override int Read(
            ref System.Text.Json.Utf8JsonReader reader,
            Type typeToConvert,
            System.Text.Json.JsonSerializerOptions options
        ) => reader.GetInt32();

        /// <summary>
        ///     Writes the converted integer as a JSON number.
        /// </summary>
        public override void Write(
            System.Text.Json.Utf8JsonWriter writer,
            int value,
            System.Text.Json.JsonSerializerOptions options
        ) => writer.WriteNumberValue(value);
    }

    /// <summary>
    ///     A minimal YAML converter type, for the same reason as <see cref="TestJsonConverter" />.
    /// </summary>
    private class TestYamlConverter : IYamlTypeConverter
    {
        /// <summary>
        ///     Identifies integers as the only type this YAML converter handles.
        /// </summary>
        public bool Accepts(Type type) => type == typeof(int);

        /// <summary>
        ///     Supplies a fixed integer for the minimal converter used in registration tests.
        /// </summary>
        public object ReadYaml(IParser parser, Type type, ObjectDeserializer rootDeserializer) => 0;

        /// <summary>
        ///     Emits the value as a YAML scalar and substitutes zero for a null value.
        /// </summary>
        public void WriteYaml(
            IEmitter emitter,
            object value,
            Type type,
            ObjectSerializer serializer
        ) => emitter.Emit(new Scalar(value?.ToString() ?? "0"));
    }

    /// <summary>A type that implements neither converter contract, for the negative-path test.</summary>
    private class NotAConverter;

    /// <summary>
    ///     Checks that generic registration accepts a type derived from the JSON converter base.
    /// </summary>
    [Fact]
    public void AddConverterGeneric_ValidJsonConverter_DoesNotThrow()
    {
        var exception = Record.Exception(SerializerService.AddConverter<TestJsonConverter>);

        Assert.Null(exception);
    }

    /// <summary>
    ///     Checks that generic registration accepts a type implementing the YAML converter
    ///     interface.
    /// </summary>
    [Fact]
    public void AddConverterGeneric_ValidYamlConverter_DoesNotThrow()
    {
        var exception = Record.Exception(SerializerService.AddConverter<TestYamlConverter>);

        Assert.Null(exception);
    }

    /// <summary>
    ///     Requires an argument exception when a type satisfies neither converter contract.
    /// </summary>
    [Fact]
    public void AddConverterGeneric_InvalidType_ThrowsArgumentException()
    {
        Assert.Throws<ArgumentException>(SerializerService.AddConverter<NotAConverter>);
    }

    /// <summary>
    ///     Checks that a prefabricated JSON converter instance can be registered.
    /// </summary>
    [Fact]
    public void AddConverter_ByInstance_Json_DoesNotThrow()
    {
        var exception = Record.Exception(() =>
            SerializerService.AddConverter(new TestJsonConverter())
        );

        Assert.Null(exception);
    }

    /// <summary>
    ///     Checks that the Type-based overload accepts a concrete JSON converter.
    /// </summary>
    [Fact]
    public void AddConverter_ByType_ValidJsonConverter_DoesNotThrow()
    {
        var exception = Record.Exception(() =>
            SerializerService.AddConverter(typeof(TestJsonConverter))
        );

        Assert.Null(exception);
    }

    /// <summary>
    ///     Requires an argument exception from Type-based registration for a non-converter.
    /// </summary>
    [Fact]
    public void AddConverter_ByType_InvalidType_ThrowsArgumentException()
    {
        Assert.Throws<ArgumentException>(() =>
            SerializerService.AddConverter(typeof(NotAConverter))
        );
    }

    /// <summary>
    ///     Checks that pairing a JSON converter type with an explicit JSON format permits
    ///     registration.
    /// </summary>
    [Fact]
    public void AddConverter_ByTypeAndFormat_Json_DispatchesToJsonSerializer()
    {
        var exception = Record.Exception(() =>
            SerializerService.AddConverter(typeof(TestJsonConverter), SerializerFormatEnum.Json)
        );

        Assert.Null(exception);
    }

    /// <summary>
    ///     Checks that XML rejects converter registration even if the supplied type is valid for
    ///     another format.
    /// </summary>
    [Fact]
    public void AddConverter_ByTypeAndFormat_UnsupportedFormat_Throws()
    {
        Assert.Throws<NotSupportedException>(() =>
            SerializerService.AddConverter(typeof(TestJsonConverter), SerializerFormatEnum.Xml)
        );
    }

    // Must be public -- System.Xml.Serialization.XmlSerializer refuses to process non-public types.
    /// <summary>
    ///     Gives all three formats the same round-trip payload. The class is public for the
    ///     framework XML serializer.
    /// </summary>
    public class Payload
    {
        /// <summary>
        ///     Holds the text compared after dispatching through the selected format.
        /// </summary>
        public string Value { get; set; }
    }

    /// <summary>
    ///     Checks the JSON dispatch path by restoring the original text through the service.
    /// </summary>
    [Fact]
    public void Serialize_Deserialize_JsonFormat_RoundTrips()
    {
        string serialized = SerializerService.Serialize(
            new Payload { Value = "x" },
            SerializerFormatEnum.Json
        );
        Payload result = SerializerService.Deserialize<Payload>(
            serialized,
            SerializerFormatEnum.Json
        );

        Assert.Equal("x", result.Value);
    }

    /// <summary>
    ///     Checks the XML dispatch path by restoring the original text through the service.
    /// </summary>
    [Fact]
    public void Serialize_Deserialize_XmlFormat_RoundTrips()
    {
        string serialized = SerializerService.Serialize(
            new Payload { Value = "x" },
            SerializerFormatEnum.Xml
        );
        Payload result = SerializerService.Deserialize<Payload>(
            serialized,
            SerializerFormatEnum.Xml
        );

        Assert.Equal("x", result.Value);
    }

    /// <summary>
    ///     Checks the YAML dispatch path by restoring the original text through the service.
    /// </summary>
    [Fact]
    public void Serialize_Deserialize_YamlFormat_RoundTrips()
    {
        string serialized = SerializerService.Serialize(
            new Payload { Value = "x" },
            SerializerFormatEnum.Yaml
        );
        Payload result = SerializerService.Deserialize<Payload>(
            serialized,
            SerializerFormatEnum.Yaml
        );

        Assert.Equal("x", result.Value);
    }

    /// <summary>
    ///     Requires an unsupported-format exception before serialization for an unrecognized format
    ///     value.
    /// </summary>
    [Fact]
    public void Serialize_UnsupportedFormat_Throws()
    {
        Assert.Throws<NotSupportedException>(() =>
            SerializerService.Serialize(new Payload(), (SerializerFormatEnum)999)
        );
    }

    /// <summary>
    ///     Requires an unsupported-format exception before deserialization for an unrecognized
    ///     format value.
    /// </summary>
    [Fact]
    public void Deserialize_UnsupportedFormat_Throws()
    {
        Assert.Throws<NotSupportedException>(() =>
            SerializerService.Deserialize<Payload>("x", (SerializerFormatEnum)999)
        );
    }

    /// <summary>
    ///     Checks both try-method success flags and the recovered property for a JSON round trip.
    /// </summary>
    [Fact]
    public void TrySerialize_TryDeserialize_JsonFormat_RoundTrip()
    {
        bool serializeSuccess = SerializerService.TrySerialize(
            new Payload { Value = "x" },
            out string json,
            SerializerFormatEnum.Json
        );
        Assert.True(serializeSuccess);

        bool deserializeSuccess = SerializerService.TryDeserialize(
            json,
            out Payload result,
            SerializerFormatEnum.Json
        );

        Assert.True(deserializeSuccess);
        Assert.Equal("x", result.Value);
    }

    /// <summary>
    ///     Checks that the service routes pretty JSON output through the indented writer.
    /// </summary>
    [Fact]
    public void SerializePretty_JsonFormat_ProducesIndentedOutput()
    {
        string pretty = SerializerService.SerializePretty(
            new Payload { Value = "x" },
            SerializerFormatEnum.Json
        );

        Assert.Contains("\n", pretty);
    }
}
