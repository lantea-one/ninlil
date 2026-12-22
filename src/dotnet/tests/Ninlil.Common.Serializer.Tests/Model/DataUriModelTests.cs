using System.Text;
using Ninlil.Common.Serializer;
using Ninlil.Common.Serializer.Model;

// Define our namespace.
namespace Ninlil.Common.Serializer.Tests.Model;

/// <summary>
///     These tests cover <see cref="DataUriModel" />: parsing with and without optional
///     parameters, validity, round trips through its string form and JSON, the implicit
///     conversions and malformed input.
/// </summary>
public class DataUriModelTests
{
    /// <summary>
    ///     A base64 text URI yields the MIME type and decoded bytes and passes validation.
    /// </summary>
    [Fact]
    public void Parses_BasicDataUri()
    {
        var uri = new DataUriModel("data:text/plain;base64,SGVsbG8=");

        Assert.Equal("text/plain", uri.MimeType);
        Assert.Equal("Hello", Encoding.UTF8.GetString(uri.Binary));
        Assert.True(uri.IsValid());
    }

    /// <summary>
    ///     The filename and charset parameters are extracted independently of the media
    ///     type.
    /// </summary>
    [Fact]
    public void Parses_DataUriWithFilenameAndCharset()
    {
        var uri = new DataUriModel(
            "data:text/plain;charset=utf-8;filename=test.txt;base64,SGVsbG8="
        );

        Assert.Equal("text/plain", uri.MimeType);
        Assert.Equal("utf-8", uri.CharacterSet);
        Assert.Equal("test.txt", uri.Filename);
    }

    /// <summary>
    ///     Base64 output for a model created from bytes matches the standard encoder.
    /// </summary>
    [Fact]
    public void FromBinary_And_ToBase64_RoundTrip()
    {
        byte[] bytes = "round trip"u8.ToArray();

        DataUriModel uri = new(bytes, "application/octet-stream");

        Assert.Equal(Convert.ToBase64String(bytes), uri.ToBase64());
    }

    /// <summary>
    ///     The implicit byte-array conversions preserve the full payload.
    /// </summary>
    [Fact]
    public void ImplicitConversion_ToAndFromByteArray()
    {
        byte[] bytes = [1, 2, 3, 4];

        DataUriModel uri = bytes;
        byte[] result = uri;

        Assert.Equal(bytes, result);
    }

    /// <summary>
    ///     Converting a model to a stream exposes its payload as readable text.
    /// </summary>
    [Fact]
    public void ImplicitConversion_ToAndFromStream()
    {
        byte[] bytes = "stream content"u8.ToArray();
        DataUriModel uri = new(bytes, "text/plain");

        using Stream stream = uri;
        using var reader = new StreamReader(stream);

        Assert.Equal("stream content", reader.ReadToEnd());
    }

    /// <summary>
    ///     The recognition helper accepts a valid URI and treats malformed, empty and null
    ///     inputs as false.
    /// </summary>
    [Fact]
    public void IsDataUri_ValidatesWithoutThrowing()
    {
        Assert.True(DataUriModel.IsDataUri("data:text/plain;base64,SGVsbG8="));
        Assert.False(DataUriModel.IsDataUri("not a data uri"));
        Assert.False(DataUriModel.IsDataUri(null));
        Assert.False(DataUriModel.IsDataUri(""));
    }

    /// <summary>
    ///     A model with no payload or media type is invalid and represents a null structured
    ///     value.
    /// </summary>
    [Fact]
    public void IsValid_EmptyModel_IsFalse()
    {
        var uri = new DataUriModel();

        Assert.False(uri.IsValid());
        Assert.True(uri.IsNull());
    }

    /// <summary>
    ///     Reparsing the string form retains the media type, filename and payload.
    /// </summary>
    [Fact]
    public void ToString_RoundTrips_ThroughParse()
    {
        var uri = new DataUriModel("data:text/plain;filename=a.txt;base64,SGVsbG8=");

        string serialized = uri.ToString();
        var reparsed = new DataUriModel(serialized);

        Assert.Equal(uri.MimeType, reparsed.MimeType);
        Assert.Equal(uri.Filename, reparsed.Filename);
        Assert.Equal(uri.Binary, reparsed.Binary);
    }

    /// <summary>
    ///     The JSON serializer preserves the media type and decoded bytes.
    /// </summary>
    [Fact]
    public void RoundTrips_ThroughJson()
    {
        var uri = new DataUriModel("data:text/plain;base64,SGVsbG8=");

        string json = JsonSerializer.Serialize(uri);
        DataUriModel result = JsonSerializer.Deserialize<DataUriModel>(json);

        Assert.Equal(uri.Binary, result.Binary);
        Assert.Equal(uri.MimeType, result.MimeType);
    }

    /// <summary>
    ///     A string outside the data URI grammar produces false and no model.
    /// </summary>
    [Fact]
    public void TryParse_MalformedInput_ReturnsFalse()
    {
        bool success = DataUriModel.TryParse("not-a-data-uri", out DataUriModel uri);

        Assert.False(success);
        Assert.Null(uri);
    }

    /// <summary>
    ///     Returns every byte value once, including values that cannot survive UTF-8 decoding.
    /// </summary>
    private static byte[] AllByteValues() =>
        Enumerable.Range(0, 256).Select(i => (byte)i).ToArray();

    /// <summary>
    ///     Asynchronous construction copies every byte value and retains the supplied
    ///     filename and MIME type.
    /// </summary>
    [Fact]
    public async Task FromStreamAsync_WithBinaryBytes_KeepsEveryByte()
    {
        byte[] bytes = AllByteValues();
        using MemoryStream stream = new(bytes);

        DataUriModel uri = await DataUriModel.FromStreamAsync(stream, "all.bin", "image/png");

        Assert.Equal(bytes, uri.Binary);
        Assert.Equal("all.bin", uri.Filename);
        Assert.Equal("image/png", uri.MimeType);
    }

    /// <summary>
    ///     The caller can seek and read the input stream after asynchronous construction.
    /// </summary>
    [Fact]
    public async Task FromStreamAsync_AfterReading_LeavesTheCallersStreamOpen()
    {
        byte[] bytes = AllByteValues();
        using MemoryStream stream = new(bytes);

        await DataUriModel.FromStreamAsync(stream, "all.bin", "image/png");

        Assert.True(stream.CanRead);
        stream.Position = 0;
        Assert.Equal(0, stream.ReadByte());
    }

    /// <summary>
    ///     Reading a PNG stream does not add a text charset parameter.
    /// </summary>
    [Fact]
    public async Task FromStreamAsync_WithBinaryBytes_SetsNoCharacterSet()
    {
        using MemoryStream stream = new(AllByteValues());

        DataUriModel uri = await DataUriModel.FromStreamAsync(stream, "all.bin", "image/png");

        Assert.Null(uri.CharacterSet);
    }

    /// <summary>
    ///     Synchronous construction preserves arbitrary bytes, including values outside
    ///     UTF-8.
    /// </summary>
    [Fact]
    public void FromStream_WithBinaryBytes_KeepsEveryByte()
    {
        byte[] bytes = AllByteValues();
        using MemoryStream stream = new(bytes);

        DataUriModel uri = DataUriModel.FromStream(stream, "all.bin", "image/png");

        Assert.Equal(bytes, uri.Binary);
    }

    /// <summary>
    ///     Stream conversion copies arbitrary bytes, leaves the source readable and omits a
    ///     charset.
    /// </summary>
    [Fact]
    public void ImplicitConversion_FromAStreamOfBinaryBytes_KeepsEveryByteAndLeavesItOpen()
    {
        byte[] bytes = AllByteValues();
        using MemoryStream stream = new(bytes);

        DataUriModel uri = stream;

        Assert.Equal(bytes, uri.Binary);
        Assert.Null(uri.CharacterSet);
        Assert.True(stream.CanRead);
    }

    /// <summary>
    ///     File conversion retains bytes and the inferred PNG type and excludes the
    ///     directory from the URI.
    /// </summary>
    [Fact]
    public void ImplicitConversion_FromAFileStream_KeepsTheFileNameOnly()
    {
        string path = Path.Combine(Path.GetTempPath(), $"ninlil-{Guid.NewGuid():N}.png");
        byte[] bytes = AllByteValues();
        File.WriteAllBytes(path, bytes);
        try
        {
            using FileStream stream = File.OpenRead(path);

            DataUriModel uri = stream;

            Assert.Equal(Path.GetFileName(path), uri.Filename);
            Assert.Equal("image/png", uri.MimeType);
            Assert.Equal(bytes, uri.Binary);
            Assert.DoesNotContain(Path.GetTempPath(), uri.ToString());
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>
    ///     A filename containing a space and a literal plus survives escaping and reparsing.
    /// </summary>
    [Fact]
    public void Filename_WithSpacesAndPlus_RoundTripsThroughTheStringForm()
    {
        DataUriModel uri = new([1, 2, 3], "image/png", "my logo+1.png");

        Assert.True(DataUriModel.TryParse(uri.ToString(), out DataUriModel parsed));

        Assert.Equal("my logo+1.png", parsed.Filename);
        Assert.Equal(uri.Binary, parsed.Binary);
    }
}
