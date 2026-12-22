using Ninlil.Common.Serializer;

// Define our namespace.
namespace Ninlil.Common.Serializer.Tests.Converter;

/// <summary>
///     These tests round-trip absolute, relative and null URIs through
///     <see cref="Serializer.Converter.UriJsonConverter" />.
/// </summary>
public class UriJsonConverterTests
{
    /// <summary>
    ///     The fixture invokes the registered URI converter on a property of a JSON object.
    /// </summary>
    private class Wrapper
    {
        /// <summary>
        ///     The address property can hold an absolute URI, relative URI or null.
        /// </summary>
        public Uri Address { get; set; }
    }

    /// <summary>
    ///     An absolute URI retains the path and query string after JSON serialization.
    /// </summary>
    [Fact]
    public void RoundTrips_AbsoluteUri()
    {
        var wrapper = new Wrapper { Address = new Uri("https://example.com/path?query=1") };

        string json = JsonSerializer.Serialize(wrapper);
        Wrapper result = JsonSerializer.Deserialize<Wrapper>(json);

        Assert.Equal(new Uri("https://example.com/path?query=1"), result.Address);
    }

    /// <summary>
    ///     A relative reference retains its path text through JSON.
    /// </summary>
    [Fact]
    public void RoundTrips_RelativeUri()
    {
        var wrapper = new Wrapper { Address = new Uri("relative/path", UriKind.Relative) };

        string json = JsonSerializer.Serialize(wrapper);
        Wrapper result = JsonSerializer.Deserialize<Wrapper>(json);

        Assert.Equal("relative/path", result.Address.ToString());
    }

    /// <summary>
    ///     An absent URI remains null through a JSON round trip.
    /// </summary>
    [Fact]
    public void RoundTrips_NullUri()
    {
        var wrapper = new Wrapper { Address = null };

        string json = JsonSerializer.Serialize(wrapper);
        Wrapper result = JsonSerializer.Deserialize<Wrapper>(json);

        Assert.Null(result.Address);
    }
}
