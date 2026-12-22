using Ninlil.Common.Extension.List;

// Define our namespace.
namespace Ninlil.Common.Extension.Tests.List;

/// <summary>
///     These tests check <see cref="ListExtension.ToConsoleString{TValue}" /> output for null,
///     empty, string and value-type lists.
/// </summary>
public class ListExtensionTests
{
    /// <summary>
    ///     A null list uses the literal <c>null</c> to distinguish it from an empty list.
    /// </summary>
    [Fact]
    public void ToConsoleStringOnNullReturnsLiteralNull()
    {
        List<string> instance = null;

        Assert.Equal("null", instance.ToConsoleString());
    }

    /// <summary>
    ///     An empty list produces an empty string without delimiters.
    /// </summary>
    [Fact]
    public void ToConsoleStringOnEmptyListReturnsEmptyBraces()
    {
        List<string> instance = [];

        Assert.Equal("", instance.ToConsoleString());
    }

    /// <summary>
    ///     List formatting separates entries with commas and omits wrapping punctuation.
    /// </summary>
    [Fact]
    public void ToConsoleStringOnPopulatedListJoinsElementsWithComma()
    {
        List<string> instance = ["one", "two", "three"];

        string result = instance.ToConsoleString();

        Assert.Equal("one,two,three", result);
    }

    /// <summary>
    ///     <c>ToStringValueObjectExtension.ListToString</c> enumerates the non-generic
    ///     <see cref="System.Collections.IEnumerable" />, so a <see cref="List{T}" /> of a value type
    ///     (like <see cref="int" />) is converted instead of throwing.
    /// </summary>
    [Fact]
    public void ToConsoleStringOnValueTypeListJoinsElementsWithComma()
    {
        List<int> instance = [1, 2, 3];

        Assert.Equal("1,2,3", instance.ToConsoleString());
    }
}
