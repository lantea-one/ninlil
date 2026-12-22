using System.Net;
using Ninlil.Common.Serializer;

// Define our namespace.
namespace Ninlil.Common.Serializer.Tests.Converter;

/// <summary>
///     This class contains unit tests for <see cref="Serializer.Converter.IpAddressJsonConverter" />,
///     verifying round-trip JSON serialization of <see cref="IPAddress" /> values, including
///     IPv4, IPv6, null, and malformed input.
/// </summary>
public class IpAddressJsonConverterTests
{
    /// <summary>
    ///     This model wraps an <see cref="IPAddress" /> property so the converter, which
    ///     <see cref="JsonSerializer" /> registers for every call, runs through the normal entry points.
    /// </summary>
    private class Wrapper
    {
        /// <summary>
        ///     The address property invokes the registered IP converter during a JSON round
        ///     trip.
        /// </summary>
        public IPAddress Address { get; set; }
    }

    /// <summary>
    ///     An IPv4 address survives JSON serialization and deserialization as the same
    ///     address.
    /// </summary>
    [Fact]
    public void RoundTrips_Ipv4Address()
    {
        var wrapper = new Wrapper { Address = IPAddress.Parse("192.168.1.1") };

        string json = JsonSerializer.Serialize(wrapper);
        Wrapper result = JsonSerializer.Deserialize<Wrapper>(json);

        Assert.Equal(IPAddress.Parse("192.168.1.1"), result.Address);
    }

    /// <summary>
    ///     An IPv6 loopback address retains its value through JSON.
    /// </summary>
    [Fact]
    public void RoundTrips_Ipv6Address()
    {
        var wrapper = new Wrapper { Address = IPAddress.Parse("::1") };

        string json = JsonSerializer.Serialize(wrapper);
        Wrapper result = JsonSerializer.Deserialize<Wrapper>(json);

        Assert.Equal(IPAddress.Parse("::1"), result.Address);
    }

    /// <summary>
    ///     The JSON round trip preserves the absence of an address.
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
    ///     A JSON string that cannot parse as an IP address produces a null property.
    /// </summary>
    [Fact]
    public void Deserialize_MalformedAddress_ReturnsNull()
    {
        Wrapper result = JsonSerializer.Deserialize<Wrapper>("""{"Address":"not-an-ip"}""");

        Assert.Null(result.Address);
    }
}
