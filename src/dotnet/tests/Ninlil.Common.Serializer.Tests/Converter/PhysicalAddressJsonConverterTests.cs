using System.Net.NetworkInformation;
using Ninlil.Common.Serializer;

// Define our namespace.
namespace Ninlil.Common.Serializer.Tests.Converter;

/// <summary>
///     These tests round-trip MAC addresses, null and malformed input through
///     <see cref="Serializer.Converter.PhysicalAddressJsonConverter" />.
/// </summary>
public class PhysicalAddressJsonConverterTests
{
    /// <summary>
    ///     The fixture invokes the JSON converter through a MAC address property.
    /// </summary>
    private class Wrapper
    {
        /// <summary>
        ///     The address property supplies a MAC address or an absent value to the
        ///     serializer.
        /// </summary>
        public PhysicalAddress Address { get; set; }
    }

    /// <summary>
    ///     A hyphenated MAC address survives a JSON round trip as the original address.
    /// </summary>
    [Fact]
    public void RoundTrips_MacAddress()
    {
        var wrapper = new Wrapper { Address = PhysicalAddress.Parse("00-11-22-33-44-55") };

        string json = JsonSerializer.Serialize(wrapper);
        Wrapper result = JsonSerializer.Deserialize<Wrapper>(json);

        Assert.Equal(PhysicalAddress.Parse("00-11-22-33-44-55"), result.Address);
    }

    /// <summary>
    ///     An absent MAC address stays null after a JSON round trip.
    /// </summary>
    [Fact]
    public void RoundTrips_NullAddress()
    {
        var wrapper = new Wrapper { Address = null };

        string json = JsonSerializer.Serialize(wrapper);
        Wrapper result = JsonSerializer.Deserialize<Wrapper>(json);

        Assert.Null(result.Address);
    }

    /// <summary>
    ///     JSON deserialization treats malformed MAC text as an absent address.
    /// </summary>
    [Fact]
    public void Deserialize_MalformedAddress_ReturnsNull()
    {
        Wrapper result = JsonSerializer.Deserialize<Wrapper>("""{"Address":"not-a-mac"}""");

        Assert.Null(result.Address);
    }
}
