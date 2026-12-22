using Ninlil.Common.Serializer;

// Define our namespace.
namespace Ninlil.Common.Serializer.Tests.Converter;

/// <summary>
///     These tests round-trip URIs through <see cref="Serializer.Converter.UriYamlConverter" />
///     with two sibling properties, to catch parser-positioning mistakes (see
///     <see cref="IpAddressYamlConverterTests" />).
/// </summary>
public class UriYamlConverterTests
{
    /// <summary>
    ///     Two URI properties allow a round trip to expose YAML reader positioning errors.
    /// </summary>
    private class Wrapper
    {
        /// <summary>
        ///     The first URI exercises conversion while another URI scalar follows it.
        /// </summary>
        public Uri First { get; set; }

        /// <summary>
        ///     The second URI checks whether the reader reaches the next property.
        /// </summary>
        public Uri Second { get; set; }
    }

    /// <summary>
    ///     Distinct absolute URIs return to their respective properties.
    /// </summary>
    [Fact]
    public void RoundTrips_TwoSiblingUris()
    {
        var wrapper = new Wrapper
        {
            First = new Uri("https://example.com/a"),
            Second = new Uri("https://example.com/b"),
        };

        string yaml = YamlSerializer.Serialize(wrapper);
        Wrapper result = YamlSerializer.Deserialize<Wrapper>(yaml);

        Assert.Equal(new Uri("https://example.com/a"), result.First);
        Assert.Equal(new Uri("https://example.com/b"), result.Second);
    }
}
