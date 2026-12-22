using Ninlil.Common.Extension.String;

// Define our namespace.
namespace Ninlil.Common.Extension.Tests.String;

/// <summary>
///     These tests run table-driven inputs through each <see cref="IsStringExtension" /> check
///     and confirm the alias methods agree with the methods they wrap.
/// </summary>
public class IsStringExtensionTests
{
    /// <summary>
    ///     Boolean recognition treats accepted false spellings as valid input and rejects
    ///     missing values.
    /// </summary>
    [Theory]
    [InlineData("true", true)]
    [InlineData("FALSE", true)]
    [InlineData("yes", true)]
    [InlineData("n", true)]
    [InlineData("on", true)]
    [InlineData("OFF", true)]
    [InlineData("1", true)]
    [InlineData("0", true)]
    [InlineData("maybe", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsBooleanRecognizesKnownBooleanWords(string value, bool expected)
    {
        Assert.Equal(expected, value.IsBoolean());
    }

    /// <summary>
    ///     Date recognition accepts an ISO calendar date and distinguishes it from malformed or
    ///     absent text.
    /// </summary>
    [Theory]
    [InlineData("2026-01-02", true)]
    [InlineData("not-a-date", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsDateRecognizesParsableDateStrings(string value, bool expected)
    {
        Assert.Equal(expected, value.IsDate());
    }

    /// <summary>
    ///     The date aliases agree on both a recognizable date and an invalid input.
    /// </summary>
    [Fact]
    public void IsDateTimeDelegatesToIsDate()
    {
        Assert.Equal("2026-01-02".IsDate(), "2026-01-02".IsDateTime());
        Assert.Equal("garbage".IsDate(), "garbage".IsDateTime());
    }

    /// <summary>
    ///     Double recognition accepts plain numbers and formatted currency while rejecting
    ///     missing values.
    /// </summary>
    [Theory]
    [InlineData("3.14", true)]
    [InlineData("$1,234.56", true)]
    [InlineData("not-a-number", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsDoubleRecognizesNumericStringsIncludingCurrencyFormatting(
        string value,
        bool expected
    )
    {
        Assert.Equal(expected, value.IsDouble());
    }

    /// <summary>
    ///     Email recognition distinguishes mailbox syntax from arbitrary text and missing
    ///     input.
    /// </summary>
    [Theory]
    [InlineData("user@example.com", true)]
    [InlineData("not-an-email", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsEmailAddressRecognizesValidEmailAddresses(string value, bool expected)
    {
        Assert.Equal(expected, value.IsEmailAddress());
    }

    /// <summary>
    ///     GUID recognition requires a parseable value and rejects empty or absent input.
    /// </summary>
    [Theory]
    [InlineData("3fa85f64-5717-4562-b3fc-2c963f66afa6", true)]
    [InlineData("not-a-guid", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsGuidRecognizesParsableGuidStrings(string value, bool expected)
    {
        Assert.Equal(expected, value.IsGuid());
    }

    /// <summary>
    ///     Integer recognition accepts signed numbers and rejects fractions.
    /// </summary>
    [Theory]
    [InlineData("42", true)]
    [InlineData("-7", true)]
    [InlineData("3.14", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsIntRecognizesParsableIntegerStrings(string value, bool expected)
    {
        Assert.Equal(expected, value.IsInt());
    }

    /// <summary>
    ///     The money alias agrees with double recognition for currency and invalid text.
    /// </summary>
    [Fact]
    public void IsMoneyDelegatesToIsDouble()
    {
        Assert.Equal("$9.99".IsDouble(), "$9.99".IsMoney());
        Assert.Equal("garbage".IsDouble(), "garbage".IsMoney());
    }
}
