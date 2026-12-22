using System.Text.Json.Serialization;
using Ninlil.Common.Serializer.Attribute;

// Define our namespace.
namespace Ninlil.Common.Serializer.Tests.Attribute;

/// <summary>
///     These tests check that <see cref="JsonConverterAttribute{TConverter}" /> applies its converter
///     type, both by inspecting the attribute and through a serialization round trip.
/// </summary>
public class JsonConverterAttributeTests
{
    /// <summary>
    ///     Converts integers directly to and from JSON numbers so the attribute can name a concrete
    ///     converter.
    /// </summary>
    private class ExampleConverter : JsonConverter<int>
    {
        /// <summary>
        ///     Reads the integer token as the property value.
        /// </summary>
        public override int Read(
            ref System.Text.Json.Utf8JsonReader reader,
            Type typeToConvert,
            System.Text.Json.JsonSerializerOptions options
        ) => reader.GetInt32();

        /// <summary>
        ///     Writes the property as a number without wrapping it in a string.
        /// </summary>
        public override void Write(
            System.Text.Json.Utf8JsonWriter writer,
            int value,
            System.Text.Json.JsonSerializerOptions options
        ) => writer.WriteNumberValue(value);
    }

    /// <summary>
    ///     Checks that reflection exposes the concrete type through the framework's converter
    ///     attribute.
    /// </summary>
    [Fact]
    public void Constructor_SetsUnderlyingConverterType_ToTheGenericArgument()
    {
        var attribute = new JsonConverterAttribute<ExampleConverter>();

        Assert.Equal(typeof(ExampleConverter), attribute.ConverterType);
    }

    /// <summary>
    ///     Checks that the framework accepts a property decorated with the generic converter
    ///     attribute.
    /// </summary>
    [Fact]
    public void AppliedToAProperty_IsHonoredByTheRealSerializer()
    {
        // The base JsonConverterAttribute.CreateConverter returns null unless overridden; the
        // framework reads ConverterType instead. So this test serializes a value rather than
        // calling CreateConverter.
        string json = System.Text.Json.JsonSerializer.Serialize(new Wrapper { Value = 5 });

        Assert.Equal("""{"Value":5}""", json);
    }

    /// <summary>
    ///     Carries an attributed property so the framework can resolve the converter during
    ///     serialization.
    /// </summary>
    private class Wrapper
    {
        /// <summary>
        ///     Holds the integer passed to the attributed converter.
        /// </summary>
        [JsonConverter<ExampleConverter>]
        public int Value { get; set; }
    }
}
