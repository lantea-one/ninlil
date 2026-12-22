using System.Net;
using System.Net.Mail;
using Ninlil.Common.Extension.String;
using Ninlil.Common.Extension.Tests.TestSupport;

// Define our namespace.
namespace Ninlil.Common.Extension.Tests.String;

/// <summary>
///     These tests convert strings to many target types with <c>GetTypeValueStringExtension</c>
///     (the class in <c>GetTypedValueStringExtension.cs</c>; the file and class names differ):
///     null-like tokens, scalars, enums, collections, dictionaries, tuples, custom delimiters and
///     quoted input, plus the <c>Can</c>/<c>Try</c> variants.
/// </summary>
public class GetTypedValueStringExtensionTests
{
    /// <summary>
    ///     This enum isolates parsing by declared name without attribute aliases.
    /// </summary>
    private enum SampleEnum
    {
        First,
        Second,
    }

    /// <summary>
    ///     Plain text survives conversion to the string target without a scalar conversion.
    /// </summary>
    [Fact]
    public void GetTypedValueOnStringReturnsTheStringUnchanged()
    {
        Assert.Equal("hello", "hello".GetTypedValue<string>());
    }

    /// <summary>
    ///     Missing values and recognized null spellings yield zero for a non-nullable integer.
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("nil")]
    [InlineData("null")]
    [InlineData("NULL")]
    public void GetTypedValueOnNullLikeTokensReturnsDefaultForAValueType(string value)
    {
        Assert.Equal(0, value.GetTypedValue<int>());
    }

    /// <summary>
    ///     A nullable integer preserves the null sentinel.
    /// </summary>
    [Fact]
    public void GetTypedValueOnNullLikeTokenReturnsNullForANullableValueType()
    {
        Assert.Null("null".GetTypedValue<int?>());
    }

    /// <summary>
    ///     An enum without external aliases still parses by its declared member name.
    /// </summary>
    [Fact]
    public void GetTypedValueOnEnumParsesByMemberName()
    {
        Assert.Equal(SampleEnum.Second, "Second".GetTypedValue<SampleEnum>());
    }

    /// <summary>
    ///     Typed conversion resolves an enum alias defined by an attribute.
    /// </summary>
    [Fact]
    public void GetTypedValue_OnAnEnumDescription_ReturnsThatMember()
    {
        Assert.Equal(
            SampleSecondValueEnum.Second,
            "second-value".GetTypedValue<SampleSecondValueEnum>()
        );
    }

    /// <summary>
    ///     The throwing overload reports an unknown enum label as a format error.
    /// </summary>
    [Fact]
    public void GetTypedValue_OnAnUnknownEnumName_ThrowsFormatException()
    {
        Assert.Throws<FormatException>(() => "nope".GetTypedValue(typeof(SampleSecondValueEnum)));
    }

    /// <summary>
    ///     Callers of the try overload receive a failure flag for an unknown enum label.
    /// </summary>
    [Fact]
    public void TryGetTypedValue_OnAnUnknownEnumName_ReturnsFalse()
    {
        Assert.False("nope".TryGetTypedValue(out SampleSecondValueEnum _));
    }

    /// <summary>
    ///     Runtime type conversion unwraps a nullable enum before matching the name.
    /// </summary>
    [Fact]
    public void GetTypedValue_OnANullableEnumName_ReturnsTheMember()
    {
        Assert.Equal(
            SampleSecondValueEnum.Second,
            "Second".GetTypedValue(typeof(SampleSecondValueEnum?))
        );
    }

    /// <summary>
    ///     Boolean aliases include words, letters and digits, with case and padding tolerated.
    /// </summary>
    [Theory]
    [InlineData("true", true)]
    [InlineData("yes", true)]
    [InlineData("t", true)]
    [InlineData("y", true)]
    [InlineData("1", true)]
    [InlineData("on", true)]
    [InlineData("ON", true)]
    [InlineData(" yes ", true)]
    [InlineData("false", false)]
    [InlineData("no", false)]
    [InlineData("off", false)]
    [InlineData("f", false)]
    [InlineData("n", false)]
    [InlineData("0", false)]
    public void GetTypedValueOnBoolean_WithABooleanWord_ReadsItWhole(string value, bool expected)
    {
        Assert.Equal(expected, value.GetTypedValue<bool>());
    }

    /// <summary>
    ///     Text that only contains a boolean word ("not" holds <c>t</c>, "maybe" holds <c>y</c>) or is
    ///     no boolean word at all is a format error, so <c>TryGetTypedValue</c> reports failure.
    /// </summary>
    [Theory]
    [InlineData("not")]
    [InlineData("maybe")]
    [InlineData("bogus")]
    [InlineData("monday")]
    [InlineData("10")]
    public void GetTypedValueOnBoolean_WithTextThatIsNoBooleanWord_ThrowsFormatException(
        string value
    )
    {
        Assert.Throws<FormatException>(() => value.GetTypedValue<bool>());
        Assert.False(value.TryGetTypedValue(out bool _));
    }

    /// <summary>
    ///     A byte conversion reads a hexadecimal value that contains an alphabetic digit.
    /// </summary>
    [Fact]
    public void GetTypedValueOnByteParsesHexadecimal()
    {
        Assert.Equal((byte)0x1A, "1A".GetTypedValue<byte>());
    }

    /// <summary>
    ///     Byte-array text round-trips the bytes through Base64.
    /// </summary>
    [Fact]
    public void GetTypedValueOnByteArrayParsesBase64()
    {
        byte[] expected = [1, 2, 3];

        Assert.Equal(expected, Convert.ToBase64String(expected).GetTypedValue<byte[]>());
    }

    /// <summary>
    ///     A one-character string yields the scalar character.
    /// </summary>
    [Fact]
    public void GetTypedValueOnCharParsesASingleCharacter()
    {
        Assert.Equal('x', "x".GetTypedValue<char>());
    }

    /// <summary>
    ///     A character array preserves each character without requiring separators.
    /// </summary>
    [Fact]
    public void GetTypedValueOnCharArrayReturnsEachCharacter()
    {
        Assert.Equal(['a', 'b', 'c'], "abc".GetTypedValue<char[]>());
    }

    /// <summary>
    ///     An ISO date is accepted without a time of day.
    /// </summary>
    [Fact]
    public void GetTypedValueOnDateOnlyParsesTheDate()
    {
        Assert.Equal(new DateOnly(2026, 1, 2), "2026-01-02".GetTypedValue<DateOnly>());
    }

    /// <summary>
    ///     An ISO timestamp keeps both the calendar date and clock components.
    /// </summary>
    [Fact]
    public void GetTypedValueOnDateTimeParsesTheDateTime()
    {
        DateTime result = "2026-01-02T03:04:05".GetTypedValue<DateTime>();

        Assert.Equal(new DateTime(2026, 1, 2, 3, 4, 5), result);
    }

    /// <summary>
    ///     A timestamp with an explicit UTC offset can be converted to an offset-aware value.
    /// </summary>
    [Fact]
    public void GetTypedValueOnDateTimeOffsetParsesTheOffsetDateTime()
    {
        DateTimeOffset result = "2026-01-02T03:04:05+00:00".GetTypedValue<DateTimeOffset>();

        Assert.Equal(new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero), result);
    }

    /// <summary>
    ///     Fractional input retains its value in a decimal target.
    /// </summary>
    [Fact]
    public void GetTypedValueOnDecimalParsesTheValue()
    {
        Assert.Equal(3.14m, "3.14".GetTypedValue<decimal>());
    }

    /// <summary>
    ///     A decimal point is recognized in the double conversion.
    /// </summary>
    [Fact]
    public void GetTypedValueOnDoubleParsesTheValue()
    {
        Assert.Equal(3.14, "3.14".GetTypedValue<double>());
    }

    /// <summary>
    ///     A fractional value can populate a single-precision target.
    /// </summary>
    [Fact]
    public void GetTypedValueOnFloatParsesTheValue()
    {
        Assert.Equal(3.14f, "3.14".GetTypedValue<float>());
    }

    /// <summary>
    ///     A GUID round-trips through its default textual representation.
    /// </summary>
    [Fact]
    public void GetTypedValueOnGuidParsesTheValue()
    {
        Guid expected = Guid.NewGuid();

        Assert.Equal(expected, expected.ToString().GetTypedValue<Guid>());
    }

    /// <summary>
    ///     Digit text is accepted for the signed 32-bit target.
    /// </summary>
    [Fact]
    public void GetTypedValueOnIntParsesTheValue()
    {
        Assert.Equal(42, "42".GetTypedValue<int>());
    }

    /// <summary>
    ///     A dotted IPv4 address becomes an address value instead of remaining raw text.
    /// </summary>
    [Fact]
    public void GetTypedValueOnIpAddressParsesTheValue()
    {
        Assert.Equal(IPAddress.Parse("192.168.1.1"), "192.168.1.1".GetTypedValue<IPAddress>());
    }

    /// <summary>
    ///     Integer text outside the 32-bit range retains its value in a 64-bit target.
    /// </summary>
    [Fact]
    public void GetTypedValueOnLongParsesTheValue()
    {
        Assert.Equal(9876543210L, "9876543210".GetTypedValue<long>());
    }

    /// <summary>
    ///     The email conversion supplies a typed address whose mailbox string is preserved.
    /// </summary>
    [Fact]
    public void GetTypedValueOnMailAddressParsesTheValue()
    {
        MailAddress result = "user@example.com".GetTypedValue<MailAddress>();

        Assert.Equal("user@example.com", result.Address);
    }

    /// <summary>
    ///     The 16-bit target receives a short from ordinary digit text.
    /// </summary>
    [Fact]
    public void GetTypedValueOnShortParsesTheValue()
    {
        Assert.Equal((short)42, "42".GetTypedValue<short>());
    }

    /// <summary>
    ///     A clock time needs no calendar date to populate a time-only target.
    /// </summary>
    [Fact]
    public void GetTypedValueOnTimeOnlyParsesTheValue()
    {
        Assert.Equal(new TimeOnly(3, 4, 5), "03:04:05".GetTypedValue<TimeOnly>());
    }

    /// <summary>
    ///     A duration can express an hour plus minutes in clock notation.
    /// </summary>
    [Fact]
    public void GetTypedValueOnTimeSpanParsesTheValue()
    {
        Assert.Equal(TimeSpan.FromMinutes(90), "01:30:00".GetTypedValue<TimeSpan>());
    }

    /// <summary>
    ///     The three unsigned integer targets all accept digit text.
    /// </summary>
    [Fact]
    public void GetTypedValueOnUnsignedIntegersParsesEachWidth()
    {
        Assert.Equal(42U, "42".GetTypedValue<uint>());
        Assert.Equal(42UL, "42".GetTypedValue<ulong>());
        Assert.Equal((ushort)42, "42".GetTypedValue<ushort>());
    }

    /// <summary>
    ///     The default comma separator supplies ordered, individually converted list items.
    /// </summary>
    [Fact]
    public void GetTypedValueOnListOfIntSplitsByDelimiterAndParsesEachElement()
    {
        List<int> result = "1,2,3".GetTypedValue<List<int>>();

        Assert.Equal([1, 2, 3], result);
    }

    /// <summary>
    ///     Array conversion fills the requested element type and retains input order.
    /// </summary>
    [Fact]
    public void GetTypedValueOnArrayOfIntSplitsByDelimiterAndParsesEachElement()
    {
        int[] result = "1,2,3".GetTypedValue<int[]>();

        Assert.Equal([1, 2, 3], result);
    }

    /// <summary>
    ///     The caller can supply a vertical bar to separate items in place of the default
    ///     comma.
    /// </summary>
    [Fact]
    public void GetTypedValueOnListHonorsACustomDelimiter()
    {
        List<int> result = "1|2|3".GetTypedValue<List<int>>("|");

        Assert.Equal([1, 2, 3], result);
    }

    /// <summary>
    ///     The non-generic entry point creates a <c>Dictionary&lt;TKey, TValue&gt;</c> of the requested
    ///     types by reflection and fills it through <c>Add</c>. LINQ's <c>ToDictionary</c> would infer
    ///     <see cref="object" /> for both, since <c>GetTypedValue(Type, ...)</c> returns
    ///     <see cref="object" />. The result must be a <c>Dictionary&lt;string, int&gt;</c>.
    /// </summary>
    [Fact]
    public void GetTypedValueOnDictionaryParsesBraceDelimitedKeyValuePairsAsATypedDictionary()
    {
        object result = "{a:1,b:2}".GetTypedValue(typeof(Dictionary<string, int>));

        Dictionary<string, int> dictionary = Assert.IsType<Dictionary<string, int>>(result);
        Assert.Equal(1, dictionary["a"]);
        Assert.Equal(2, dictionary["b"]);
    }

    /// <summary>
    ///     The generic cast depends on the runtime converter returning the requested key and value
    ///     types. A dictionary of objects cannot satisfy that cast.
    /// </summary>
    [Fact]
    public void GetTypedValueGenericOnDictionaryReturnsATypedDictionary()
    {
        Dictionary<string, int> result = "{a:1,b:2}".GetTypedValue<Dictionary<string, int>>();

        Assert.Equal(1, result["a"]);
        Assert.Equal(2, result["b"]);
    }

    /// <summary>
    ///     Missing braces identify invalid dictionary syntax before entries are converted.
    /// </summary>
    [Fact]
    public void GetTypedValueOnDictionaryThrowsWhenNotBraceDelimited()
    {
        Assert.Throws<ArgumentException>(() => "a:1,b:2".GetTypedValue<Dictionary<string, int>>());
    }

    /// <summary>
    ///     The null sentinel represents an absent dictionary.
    /// </summary>
    [Fact]
    public void GetTypedValueOnDictionaryWithNullTokenReturnsNull()
    {
        Assert.Null("null".GetTypedValue<Dictionary<string, int>>());
    }

    /// <summary>
    ///     Empty braces represent a present dictionary with no entries.
    /// </summary>
    [Fact]
    public void GetTypedValueOnDictionaryWithEmptyBracesReturnsAnEmptyDictionary()
    {
        Dictionary<string, int> result = "{}".GetTypedValue<Dictionary<string, int>>();

        Assert.Empty(result);
    }

    /// <summary>
    ///     A single-element tuple is not supported: the tuple branch requires at least two element
    ///     types, because its parenthesized syntax cannot tell a one-element tuple from a
    ///     parenthesized value. It always throws for that shape.
    /// </summary>
    [Fact]
    public void GetTypedValueOnASingleElementTupleThrowsDueToTheElementCountGuard()
    {
        ArgumentException exception = Assert.Throws<ArgumentException>(() =>
            "(5)".GetTypedValue<Tuple<int>>()
        );
        Assert.Contains("Expected at least two element types", exception.Message);
    }

    /// <summary>
    ///     <c>IsTypeExtension.IsTuple</c> recognizes every tuple arity (see <c>IsTypeExtensionTests</c>)
    ///     and the branch constructs a tuple instance rather than returning an untyped
    ///     <see cref="System.Collections.Generic.IEnumerable{T}" />, so a multi-element tuple parses.
    /// </summary>
    [Fact]
    public void GetTypedValueOnAMultiElementTupleParsesEachElement()
    {
        Tuple<int, string, bool> result = "(5,hello,true)".GetTypedValue<
            Tuple<int, string, bool>
        >();

        Assert.Equal(5, result.Item1);
        Assert.Equal("hello", result.Item2);
        Assert.True(result.Item3);
    }

    /// <summary>
    ///     The tuple branch's element-count check splits on the <c>delimiter</c> argument rather than
    ///     a hardcoded comma, so a custom delimiter such as <c>"]-["</c> lets an element contain a
    ///     comma.
    /// </summary>
    [Fact]
    public void GetTypedValueOnATupleWithACustomDelimiterParsesEachElement()
    {
        Tuple<int, string, bool> result = "(5]-[hello, world]-[true)".GetTypedValue<
            Tuple<int, string, bool>
        >("]-[");

        Assert.Equal(5, result.Item1);
        Assert.Equal("hello, world", result.Item2);
        Assert.True(result.Item3);
    }

    /// <summary>
    ///     The capability check accepts input that can populate the requested integer type.
    /// </summary>
    [Fact]
    public void CanGetTypedValueReturnsTrueForAParsableValue()
    {
        Assert.True("42".CanGetTypedValue<int>());
    }

    /// <summary>
    ///     The capability check reports false for malformed integer text.
    /// </summary>
    [Fact]
    public void CanGetTypedValueReturnsFalseForAnUnparsableValue()
    {
        Assert.False("not-a-number".CanGetTypedValue<int>());
    }

    /// <summary>
    ///     A successful try conversion exposes the parsed integer along with its success flag.
    /// </summary>
    [Fact]
    public void TryGetTypedValueReturnsTrueAndTheParsedValueForAParsableInput()
    {
        bool success = "42".TryGetTypedValue(out int result);

        Assert.True(success);
        Assert.Equal(42, result);
    }

    /// <summary>
    ///     A failed integer conversion clears the output to its default.
    /// </summary>
    [Fact]
    public void TryGetTypedValueReturnsFalseAndTheDefaultValueForAnUnparsableInput()
    {
        bool success = "not-a-number".TryGetTypedValue(out int result);

        Assert.False(success);
        Assert.Equal(0, result);
    }

    /// <summary>
    ///     A failed GUID conversion yields the empty GUID together with the failure flag.
    /// </summary>
    [Fact]
    public void TryGetTypedValueForAReferenceTypeReturnsFalseAndNullForAnUnparsableInput()
    {
        bool success = "not-a-guid-or-object".TryGetTypedValue(out Guid result);

        Assert.False(success);
        Assert.Equal(Guid.Empty, result);
    }

    /// <summary>
    ///     <c>IsTypeExtension</c> does not report <see cref="object" /> as a collection (see
    ///     <c>IsTypeExtensionTests</c>), so <c>GetTypedValue(instance, typeof(object), ...)</c> reaches
    ///     its fallback and returns the raw string instead of taking the list branch and throwing.
    /// </summary>
    [Fact]
    public void GetTypedValueOnObjectTypePassesTheRawStringThrough()
    {
        object result = "raw-value".GetTypedValue(typeof(object));

        Assert.Equal("raw-value", result);
    }

    /// <summary>
    ///     <c>GetTypedValue</c> runs every input through <c>SanitizeForValueTyping()</c> (default
    ///     <c>depth: 13</c>) first, and that method strips the quote pair only once (see
    ///     <c>SanitizeStringExtensionTests</c>), so a short quoted string is unwrapped instead of
    ///     throwing.
    /// </summary>
    [Fact]
    public void GetTypedValueOnAShortQuotedStringUnwrapsTheQuotes()
    {
        Assert.Equal("hello", "\"hello\"".GetTypedValue<string>());
    }
}
