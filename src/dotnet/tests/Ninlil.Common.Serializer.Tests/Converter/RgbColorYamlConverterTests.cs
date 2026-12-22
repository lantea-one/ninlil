using System.Drawing;
using Ninlil.Common.Serializer;

// Define our namespace.
namespace Ninlil.Common.Serializer.Tests.Converter;

/// <summary>
///     These tests round-trip the non-nullable and nullable <see cref="Color" /> forms through
///     <see cref="Serializer.Converter.RgbColorYamlConverter" />, with sibling properties to catch
///     parser-positioning mistakes (see <see cref="IpAddressYamlConverterTests" />).
/// </summary>
public class RgbColorYamlConverterTests
{
    /// <summary>
    ///     The fixture places non-nullable and nullable colors side by side in a YAML
    ///     mapping.
    /// </summary>
    private class Wrapper
    {
        /// <summary>
        ///     The required property represents a missing color with the empty sentinel.
        /// </summary>
        public Color Color { get; set; }

        /// <summary>
        ///     The sibling property represents a missing color with null.
        /// </summary>
        public Color? NullableColor { get; set; }
    }

    /// <summary>
    ///     The first color retains all three channels and the reader still reaches the
    ///     nullable sibling.
    /// </summary>
    [Fact]
    public void RoundTrips_Color()
    {
        var wrapper = new Wrapper
        {
            Color = Color.FromArgb(255, 5, 6, 7),
            NullableColor = Color.FromArgb(255, 8, 9, 10),
        };

        string yaml = YamlSerializer.Serialize(wrapper);
        Wrapper result = YamlSerializer.Deserialize<Wrapper>(yaml);

        Assert.Equal(5, result.Color.R);
        Assert.Equal(6, result.Color.G);
        Assert.Equal(7, result.Color.B);
        Assert.NotNull(result.NullableColor);
        Assert.Equal(8, result.NullableColor.Value.R);
    }

    /// <summary>
    ///     The two color properties retain their distinct empty and null representations.
    /// </summary>
    [Fact]
    public void RoundTrips_EmptyColor_AsColorEmpty()
    {
        var wrapper = new Wrapper { Color = Color.Empty, NullableColor = null };

        string yaml = YamlSerializer.Serialize(wrapper);
        Wrapper result = YamlSerializer.Deserialize<Wrapper>(yaml);

        Assert.Equal(Color.Empty, result.Color);
        Assert.Null(result.NullableColor);
    }

    /// <summary>
    ///     Malformed color text returns the empty color sentinel instead of causing
    ///     deserialization to fail.
    /// </summary>
    [Fact]
    public void Deserialize_MalformedColor_ReturnsEmpty_NotThrow()
    {
        Wrapper result = YamlSerializer.Deserialize<Wrapper>("color: \"not-a-color\"\n");

        Assert.Equal(Color.Empty, result.Color);
    }
}
