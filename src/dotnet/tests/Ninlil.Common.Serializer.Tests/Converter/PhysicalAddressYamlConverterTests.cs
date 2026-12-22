using System.Net.NetworkInformation;
using Ninlil.Common.Serializer;

// Define our namespace.
namespace Ninlil.Common.Serializer.Tests.Converter;

/// <summary>
///     These tests round-trip MAC addresses through
///     <see cref="Serializer.Converter.PhysicalAddressYamlConverter" /> with two sibling properties,
///     to catch parser-positioning mistakes (see <see cref="IpAddressYamlConverterTests" />).
/// </summary>
public class PhysicalAddressYamlConverterTests
{
    /// <summary>
    ///     Two MAC address properties expose whether the converter positions the YAML reader
    ///     correctly.
    /// </summary>
    private class Wrapper
    {
        /// <summary>
        ///     The first address exercises conversion before another MAC scalar is read.
        /// </summary>
        public PhysicalAddress First { get; set; }

        /// <summary>
        ///     The second address checks that the converter leaves the next scalar
        ///     available.
        /// </summary>
        public PhysicalAddress Second { get; set; }
    }

    /// <summary>
    ///     Two distinct MAC addresses return to their own properties after YAML
    ///     serialization.
    /// </summary>
    [Fact]
    public void RoundTrips_TwoSiblingAddresses()
    {
        var wrapper = new Wrapper
        {
            First = PhysicalAddress.Parse("00-11-22-33-44-55"),
            Second = PhysicalAddress.Parse("AA-BB-CC-DD-EE-FF"),
        };

        string yaml = YamlSerializer.Serialize(wrapper);
        Wrapper result = YamlSerializer.Deserialize<Wrapper>(yaml);

        Assert.Equal(PhysicalAddress.Parse("00-11-22-33-44-55"), result.First);
        Assert.Equal(PhysicalAddress.Parse("AA-BB-CC-DD-EE-FF"), result.Second);
    }

    /// <summary>
    ///     Malformed MAC text yields a null address without a YAML parsing exception.
    /// </summary>
    [Fact]
    public void Deserialize_MalformedAddress_ReturnsNull()
    {
        Wrapper result = YamlSerializer.Deserialize<Wrapper>("first: \"not-a-mac\"\n");

        Assert.Null(result.First);
    }
}
