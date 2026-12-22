using Ninlil.Common.Serializer;

// Define our namespace.
namespace Ninlil.Common.Serializer.Tests.Converter;

/// <summary>
///     These tests round-trip versions through <see cref="Serializer.Converter.VersionYamlConverter" />
///     with sibling properties, to catch parser-positioning mistakes (see
///     <see cref="IpAddressYamlConverterTests" />). The library has no JSON version converter.
/// </summary>
public class VersionYamlConverterTests
{
    /// <summary>
    ///     The fixture keeps two version values adjacent to exercise YAML reader
    ///     positioning.
    /// </summary>
    private class Wrapper
    {
        /// <summary>
        ///     The first version includes a build component and precedes another version
        ///     scalar.
        /// </summary>
        public Version First { get; set; }

        /// <summary>
        ///     The second version lacks a build component and checks parser advancement past
        ///     the first.
        /// </summary>
        public Version Second { get; set; }
    }

    /// <summary>
    ///     Version values with different component counts retain their respective values and
    ///     positions.
    /// </summary>
    [Fact]
    public void RoundTrips_TwoSiblingVersions()
    {
        var wrapper = new Wrapper { First = new Version(1, 2, 3), Second = new Version(4, 5) };

        string yaml = YamlSerializer.Serialize(wrapper);
        Wrapper result = YamlSerializer.Deserialize<Wrapper>(yaml);

        Assert.Equal(new Version(1, 2, 3), result.First);
        Assert.Equal(new Version(4, 5), result.Second);
    }

    /// <summary>
    ///     A malformed version scalar maps to a null property.
    /// </summary>
    [Fact]
    public void Deserialize_MalformedVersion_ReturnsNull()
    {
        Wrapper result = YamlSerializer.Deserialize<Wrapper>("first: \"not-a-version\"\n");

        Assert.Null(result.First);
    }
}
