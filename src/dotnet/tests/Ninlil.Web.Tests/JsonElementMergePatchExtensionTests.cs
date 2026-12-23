using System.Globalization;
using System.Text.Json;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Exceptions;
using Ninlil.Web.Extension;

// Define our namespace.
namespace Ninlil.Web.Tests;

/// <summary>
///     This class covers the typed readers of <see cref="JsonElementMergePatchExtension" /> as
///     pure unit tests (no host): each reader accepts its own JSON kind, rejects every other kind
///     and <c>null</c> with a <see cref="ValidationException" /> that names the field, and keeps
///     its ranges inclusive at both ends.
/// </summary>
public class JsonElementMergePatchExtensionTests
{
    private static JsonElement Parse(string json) => JsonDocument.Parse(json).RootElement.Clone();

    /// <summary>
    ///     A missing property does not ask any of the typed readers to update its field.
    /// </summary>
    [Fact]
    public void Readers_WhenTheFieldIsAbsent_ReturnFalse()
    {
        JsonElement patch = Parse("{}");

        Assert.False(patch.TryGetMergePatchBoolean("x", out _));
        Assert.False(patch.TryGetMergePatchInt32("x", out _, 0, 1));
        Assert.False(patch.TryGetMergePatchDouble("x", out _, 0, 1));
        Assert.False(patch.TryGetMergePatchString("x", out _, false));
        Assert.False(patch.TryGetMergePatchDuration("x", out _, TimeSpan.Zero, TimeSpan.MaxValue));
        Assert.False(patch.TryGetMergePatchStringList("x", out _, false));
        Assert.False(patch.TryGetMergePatchEnum("x", out DayOfWeek _));
    }

    /// <summary>
    ///     A non-object patch has no named properties for the boolean reader to apply.
    /// </summary>
    [Fact]
    public void Readers_WhenTheBodyIsNotAnObject_ReturnFalse()
    {
        Assert.False(Parse("[]").TryGetMergePatchBoolean("x", out _));
    }

    /// <summary>
    ///     Both JSON boolean tokens survive reading as their corresponding boolean values.
    /// </summary>
    [Theory]
    [InlineData("true", true)]
    [InlineData("false", false)]
    public void Boolean_WithABoolean_ReturnsIt(string json, bool expected)
    {
        Assert.True(Parse($"{{\"x\":{json}}}").TryGetMergePatchBoolean("x", out bool value));
        Assert.Equal(expected, value);
    }

    /// <summary>
    ///     The boolean reader reports the property name when the supplied token has another kind.
    /// </summary>
    [Theory]
    [InlineData("\"true\"")]
    [InlineData("1")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{}")]
    public void Boolean_WithAnyOtherKind_ThrowsNamingTheField(string json)
    {
        ValidationException ex = Assert.Throws<ValidationException>(() =>
            Parse($"{{\"x\":{json}}}").TryGetMergePatchBoolean("x", out _)
        );
        Assert.Contains("'x'", ex.Message);
    }

    /// <summary>
    ///     Integer range checks accept both boundaries of the allowed interval.
    /// </summary>
    [Theory]
    [InlineData("1")]
    [InlineData("10")]
    [InlineData("5")]
    public void Int32_InsideTheRangeInclusive_ReturnsIt(string json)
    {
        Assert.True(Parse($"{{\"x\":{json}}}").TryGetMergePatchInt32("x", out int value, 1, 10));
        Assert.Equal(int.Parse(json), value);
    }

    /// <summary>
    ///     An invalid whole-number property produces an error with the property and accepted
    ///     range.
    /// </summary>
    [Theory]
    [InlineData("0")]
    [InlineData("11")]
    [InlineData("1.5")]
    [InlineData("99999999999")]
    [InlineData("\"5\"")]
    [InlineData("true")]
    [InlineData("null")]
    [InlineData("[]")]
    public void Int32_OutsideTheRangeOrOfAnotherKind_ThrowsNamingTheFieldAndRange(string json)
    {
        ValidationException ex = Assert.Throws<ValidationException>(() =>
            Parse($"{{\"x\":{json}}}").TryGetMergePatchInt32("x", out _, 1, 10)
        );
        Assert.Equal("'x' must be a whole number between 1 and 10.", ex.Message);
    }

    /// <summary>
    ///     A nested integer validation error uses the caller's full field path.
    /// </summary>
    [Fact]
    public void Int32_WithAFieldPath_NamesThePathInTheMessage()
    {
        ValidationException ex = Assert.Throws<ValidationException>(() =>
            Parse("{\"x\":\"a\"}").TryGetMergePatchInt32("x", out _, 1, 10, "outer.x")
        );
        Assert.Contains("'outer.x'", ex.Message);
    }

    /// <summary>
    ///     Both endpoints of the allowed floating-point range are accepted along with values in
    ///     between.
    /// </summary>
    [Theory]
    [InlineData("0.5", 0.5)]
    [InlineData("0", 0.0)]
    [InlineData("2", 2.0)]
    public void Double_InsideTheRangeInclusive_ReturnsIt(string json, double expected)
    {
        Assert.True(Parse($"{{\"x\":{json}}}").TryGetMergePatchDouble("x", out double value, 0, 2));
        Assert.Equal(expected, value);
    }

    /// <summary>
    ///     An out-of-range or nonfinite numeric input fails with the property identified.
    /// </summary>
    [Theory]
    [InlineData("-0.1")]
    [InlineData("2.1")]
    [InlineData("1e999")]
    [InlineData("\"1\"")]
    [InlineData("false")]
    [InlineData("null")]
    public void Double_OutsideTheRangeOrNotFinite_ThrowsNamingTheField(string json)
    {
        ValidationException ex = Assert.Throws<ValidationException>(() =>
            Parse($"{{\"x\":{json}}}").TryGetMergePatchDouble("x", out _, 0, 2)
        );
        Assert.Contains("'x'", ex.Message);
    }

    /// <summary>
    ///     A JSON string is returned as the value of the corresponding patch property.
    /// </summary>
    [Fact]
    public void String_WithAString_ReturnsIt()
    {
        Assert.True(Parse("{\"x\":\"abc\"}").TryGetMergePatchString("x", out string value, false));
        Assert.Equal("abc", value);
    }

    /// <summary>
    ///     When null is enabled for a string field, explicit null counts as a supplied value.
    /// </summary>
    [Fact]
    public void String_WithNullWhereNullIsAllowed_ReturnsTrueAndNull()
    {
        Assert.True(Parse("{\"x\":null}").TryGetMergePatchString("x", out string value, true));
        Assert.Null(value);
    }

    /// <summary>
    ///     An incompatible JSON token is rejected with the affected string property named.
    /// </summary>
    [Theory]
    [InlineData("null", false)]
    [InlineData("1", false)]
    [InlineData("1", true)]
    [InlineData("true", true)]
    [InlineData("[]", false)]
    public void String_WithAnythingElse_ThrowsNamingTheField(string json, bool allowNull)
    {
        ValidationException ex = Assert.Throws<ValidationException>(() =>
            Parse($"{{\"x\":{json}}}").TryGetMergePatchString("x", out _, allowNull)
        );
        Assert.Contains("'x'", ex.Message);
    }

    /// <summary>
    ///     Duration text is accepted at the inclusive interval limits and maps to its precise
    ///     TimeSpan.
    /// </summary>
    [Theory]
    [InlineData("00:00:30", 30)]
    [InlineData("00:00:01", 1)]
    [InlineData("01:00:00", 3600)]
    public void Duration_InsideTheRangeInclusive_ReturnsIt(string text, int seconds)
    {
        Assert.True(
            Parse($"{{\"x\":\"{text}\"}}")
                .TryGetMergePatchDuration(
                    "x",
                    out TimeSpan value,
                    TimeSpan.FromSeconds(1),
                    TimeSpan.FromHours(1)
                )
        );
        Assert.Equal(TimeSpan.FromSeconds(seconds), value);
    }

    /// <summary>
    ///     A malformed or out-of-range duration error identifies the property and expected time
    ///     format.
    /// </summary>
    [Theory]
    [InlineData("\"00:00:00\"")]
    [InlineData("\"-00:00:05\"")]
    [InlineData("\"01:00:01\"")]
    [InlineData("\"not-a-timespan\"")]
    [InlineData("\"\"")]
    [InlineData("30")]
    [InlineData("null")]
    [InlineData("true")]
    public void Duration_OutsideTheRangeOrUnparseableOrOfAnotherKind_ThrowsNamingTheField(
        string json
    )
    {
        ValidationException ex = Assert.Throws<ValidationException>(() =>
            Parse($"{{\"x\":{json}}}")
                .TryGetMergePatchDuration(
                    "x",
                    out _,
                    TimeSpan.FromSeconds(1),
                    TimeSpan.FromHours(1)
                )
        );
        Assert.Contains("'x'", ex.Message);
        Assert.Contains("hh:mm:ss", ex.Message);
    }

    /// <summary>
    ///     Fractional seconds use the invariant decimal separator regardless of the thread's
    ///     culture.
    /// </summary>
    [Fact]
    public void Duration_ParsesWithTheInvariantCultureWhateverTheCurrentCultureIs()
    {
        CultureInfo original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");

            // A decimal comma is invalid for the invariant culture and must not be accepted just
            // because the server runs under de-DE.
            Assert.Throws<ValidationException>(() =>
                Parse("{\"x\":\"00:00:01,5\"}")
                    .TryGetMergePatchDuration("x", out _, TimeSpan.Zero, TimeSpan.FromHours(1))
            );
            Assert.True(
                Parse("{\"x\":\"00:00:01.5\"}")
                    .TryGetMergePatchDuration(
                        "x",
                        out TimeSpan value,
                        TimeSpan.Zero,
                        TimeSpan.FromHours(1)
                    )
            );
            Assert.Equal(TimeSpan.FromSeconds(1.5), value);
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    /// <summary>
    ///     The largest supported timer interval can be read, while increasing it by one
    ///     millisecond is rejected.
    /// </summary>
    [Fact]
    public void Duration_AtTheTimerMaximum_IsAcceptedAndOneMillisecondMoreIsRejected()
    {
        TimeSpan max = JsonElementMergePatchExtension.TimerMaximum;
        Assert.Equal(TimeSpan.FromMilliseconds(uint.MaxValue - 1), max);

        string atMax = max.ToString("c", CultureInfo.InvariantCulture);
        string overMax = (max + TimeSpan.FromMilliseconds(1)).ToString(
            "c",
            CultureInfo.InvariantCulture
        );

        Assert.True(
            Parse($"{{\"x\":\"{atMax}\"}}")
                .TryGetMergePatchDuration("x", out TimeSpan value, TimeSpan.Zero, max)
        );
        Assert.Equal(max, value);
        Assert.Throws<ValidationException>(() =>
            Parse($"{{\"x\":\"{overMax}\"}}")
                .TryGetMergePatchDuration("x", out _, TimeSpan.Zero, max)
        );
        Assert.Throws<ValidationException>(() =>
            Parse("{\"x\":\"10675199.00:00:00\"}")
                .TryGetMergePatchDuration("x", out _, TimeSpan.Zero, max)
        );
    }

    /// <summary>
    ///     The HTTP timeout limit preserves the largest representable signed 32-bit count of
    ///     milliseconds.
    /// </summary>
    [Fact]
    public void HttpTimeoutMaximum_IsInt32MaxMilliseconds()
    {
        Assert.Equal(
            TimeSpan.FromMilliseconds(int.MaxValue),
            JsonElementMergePatchExtension.HttpTimeoutMaximum
        );
    }

    /// <summary>
    ///     A string array preserves element values and their order in the patch.
    /// </summary>
    [Fact]
    public void StringList_WithAnArrayOfStrings_ReturnsTheElements()
    {
        Assert.True(
            Parse("{\"x\":[\"a\",\"b\"]}")
                .TryGetMergePatchStringList("x", out List<string> v, false)
        );
        Assert.Equal(["a", "b"], v);
    }

    /// <summary>
    ///     An empty array supplies an empty replacement list instead of omitting the field.
    /// </summary>
    [Fact]
    public void StringList_WithAnEmptyArray_ReturnsAnEmptyList()
    {
        Assert.True(Parse("{\"x\":[]}").TryGetMergePatchStringList("x", out List<string> v, false));
        Assert.Empty(v);
    }

    /// <summary>
    ///     Explicit null clears a nullable list and still counts as a supplied patch.
    /// </summary>
    [Fact]
    public void StringList_WithNullWhereNullIsAllowed_ReturnsTrueAndNull()
    {
        Assert.True(
            Parse("{\"x\":null}").TryGetMergePatchStringList("x", out List<string> v, true)
        );
        Assert.Null(v);
    }

    /// <summary>
    ///     A malformed list input causes an error that names the field.
    /// </summary>
    [Theory]
    [InlineData("null", false)]
    [InlineData("\"a\"", true)]
    [InlineData("1", false)]
    [InlineData("{}", false)]
    [InlineData("[1]", false)]
    [InlineData("[\"a\",null]", true)]
    [InlineData("[[\"a\"]]", false)]
    public void StringList_WithAnythingElse_ThrowsNamingTheField(string json, bool allowNull)
    {
        ValidationException ex = Assert.Throws<ValidationException>(() =>
            Parse($"{{\"x\":{json}}}").TryGetMergePatchStringList("x", out _, allowNull)
        );
        Assert.Contains("'x'", ex.Message);
    }

    /// <summary>
    ///     A declared name is accepted across case variants and converted to its enum value.
    /// </summary>
    [Theory]
    [InlineData("\"Monday\"", DayOfWeek.Monday)]
    [InlineData("\"friday\"", DayOfWeek.Friday)]
    [InlineData("\"SUNDAY\"", DayOfWeek.Sunday)]
    public void Enum_WithADefinedNameInAnyCase_ReturnsIt(string json, DayOfWeek expected)
    {
        Assert.True(Parse($"{{\"x\":{json}}}").TryGetMergePatchEnum("x", out DayOfWeek value));
        Assert.Equal(expected, value);
    }

    /// <summary>
    ///     Invalid enum inputs name the field and include a representative allowed name for
    ///     guidance.
    /// </summary>
    [Theory]
    [InlineData("\"Funday\"")]
    [InlineData("\"1\"")]
    [InlineData("1")]
    [InlineData("null")]
    [InlineData("true")]
    [InlineData("[]")]
    public void Enum_WithAnUndefinedNameOrAnotherKind_ThrowsNamingTheField(string json)
    {
        ValidationException ex = Assert.Throws<ValidationException>(() =>
            Parse($"{{\"x\":{json}}}").TryGetMergePatchEnum("x", out DayOfWeek _)
        );
        Assert.Contains("'x'", ex.Message);
        Assert.Contains("Monday", ex.Message);
    }

    /// <summary>
    ///     The strict enum reader maps a declared zone type name to the matching member.
    /// </summary>
    [Theory]
    [InlineData("\"Primary\"", ZoneTypeEnum.Primary)]
    [InlineData("\" stub \"", ZoneTypeEnum.Stub)]
    public void GetEnumName_ForADeclaredName_ReturnsTheMember(string json, ZoneTypeEnum expected) =>
        Assert.Equal(expected, Parse(json).GetEnumName<ZoneTypeEnum>("type"));

    /// <summary>
    ///     A non-name token in the strict enum reader raises a validation exception identifying
    ///     the property.
    /// </summary>
    [Theory]
    [InlineData("1")]
    [InlineData("\"1\"")]
    [InlineData("\"99\"")]
    [InlineData("null")]
    [InlineData("true")]
    [InlineData("\"Nope\"")]
    public void GetEnumName_ForANonNameValue_ThrowsValidationExceptionNamingTheField(string json)
    {
        ValidationException ex = Assert.Throws<ValidationException>(() =>
            Parse(json).GetEnumName<ZoneTypeEnum>("type")
        );

        Assert.Contains("'type'", ex.Message);
        Assert.Contains("Primary", ex.Message);
    }

    /// <summary>
    ///     The strict enum reader accepts a wire alias as well as a declared member name.
    /// </summary>
    [Fact]
    public void GetEnumName_ForAWireName_ReturnsTheMember() =>
        Assert.Equal(
            DnssecAlgorithmEnum.RsaSha256,
            Parse("\"RSASHA256\"").GetEnumName<DnssecAlgorithmEnum>("algorithm")
        );
}
