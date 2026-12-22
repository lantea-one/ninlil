using Ninlil.Common.Serializer;
using Ninlil.Common.Serializer.Model;
using YamlDotNet.Core;

// Define our namespace.
namespace Ninlil.Common.Serializer.Tests.Converter;

/// <summary>
///     These tests cover <see cref="Serializer.Converter.StructuredStringYamlConverter{TObject}" />
///     through <see cref="TimeStringModel" />, with sibling properties to catch parser-positioning
///     mistakes (see <see cref="IpAddressYamlConverterTests" />). Text that does not parse and
///     non-scalar nodes are refused with a <see cref="YamlException" />; empty, blank and plain null
///     scalars read as null.
/// </summary>
public class StructuredStringYamlConverterTests
{
    /// <summary>
    ///     Adjacent durations expose whether the YAML converter advances correctly between
    ///     scalars.
    /// </summary>
    private class Wrapper
    {
        /// <summary>
        ///     The first duration is read before the converter moves to the next scalar.
        /// </summary>
        public TimeStringModel First { get; set; }

        /// <summary>
        ///     The second duration verifies that consuming the first leaves its sibling
        ///     intact.
        /// </summary>
        public TimeStringModel Second { get; set; }
    }

    /// <summary>
    ///     A minutes value and a distinct hours value return to their respective properties.
    /// </summary>
    [Fact]
    public void RoundTrips_TwoSiblingValues()
    {
        var wrapper = new Wrapper
        {
            First = TimeStringModel.FromString("5m"),
            Second = TimeStringModel.FromString("1h"),
        };

        string yaml = YamlSerializer.Serialize(wrapper);
        Wrapper result = YamlSerializer.Deserialize<Wrapper>(yaml);

        Assert.Equal("5m", result.First.ToString());
        Assert.Equal("1h", result.Second.ToString());
    }

    /// <summary>
    ///     An explicitly quoted empty scalar yields no duration.
    /// </summary>
    [Fact]
    public void Deserialize_EmptyString_ReturnsNull()
    {
        Wrapper result = YamlSerializer.Deserialize<Wrapper>("first: \"\"\n");

        Assert.Null(result.First);
    }

    /// <summary>
    ///     Blank scalars and the plain YAML null spellings yield no duration.
    /// </summary>
    /// <param name="yaml">
    ///     A mapping whose first duration contains blank text or a plain null.
    /// </param>
    [Theory]
    [InlineData("first: ~\n")]
    [InlineData("first: null\n")]
    [InlineData("first: Null\n")]
    [InlineData("first: NULL\n")]
    [InlineData("first:\n")]
    [InlineData("first: ''\n")]
    [InlineData("first: '   '\n")]
    public void Deserialize_BlankOrPlainNullScalar_ReturnsNull(string yaml)
    {
        Wrapper result = YamlSerializer.Deserialize<Wrapper>(yaml);

        Assert.Null(result.First);
    }

    /// <summary>
    ///     A non-duration scalar reports its text and the source span of the invalid value.
    /// </summary>
    [Fact]
    public void Deserialize_TextThatDoesNotParse_ThrowsYamlExceptionWithTheScalarMarks()
    {
        YamlException exception = Assert.Throws<YamlException>(() =>
            YamlSerializer.Deserialize<Wrapper>("first: not a time\n")
        );

        Assert.Contains("not a time", exception.Message);
        Assert.Equal(0, exception.Start.Line - 1);
        Assert.True(exception.End.Column > exception.Start.Column);
    }

    /// <summary>
    ///     Quoting the null word makes it ordinary text that must satisfy the duration
    ///     grammar.
    /// </summary>
    [Fact]
    public void Deserialize_AQuotedNullWord_IsNotANullAndThrows()
    {
        // Only the plain forms are YAML nulls; a quoted word is text and must parse as a value.
        Assert.Throws<YamlException>(() => YamlSerializer.Deserialize<Wrapper>("first: 'null'\n"));
    }

    /// <summary>
    ///     A mapping in place of a duration reports the location of that node.
    /// </summary>
    [Fact]
    public void Deserialize_AMappingNode_ThrowsYamlExceptionWithTheNodeMarks()
    {
        YamlException exception = Assert.Throws<YamlException>(() =>
            YamlSerializer.Deserialize<Wrapper>("first: {a: 1}\nsecond: 1h\n")
        );

        Assert.Equal(0, exception.Start.Line - 1);
    }

    /// <summary>
    ///     A sequence in place of a duration is rejected even with a valid sibling value.
    /// </summary>
    [Fact]
    public void Deserialize_ASequenceNode_ThrowsYamlException()
    {
        Assert.Throws<YamlException>(() =>
            YamlSerializer.Deserialize<Wrapper>("first: [a, b]\nsecond: 1h\n")
        );
    }
}
