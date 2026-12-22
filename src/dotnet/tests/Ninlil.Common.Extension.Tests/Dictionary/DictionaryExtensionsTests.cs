using Ninlil.Common.Extension.Dictionary;

// Define our namespace.
namespace Ninlil.Common.Extension.Tests.Dictionary;

/// <summary>
///     These tests cover <see cref="DictionaryExtensions" />: merging with and without overwrite,
///     and console formatting.
/// </summary>
public class DictionaryExtensionsTests
{
    /// <summary>
    ///     A default merge updates the original dictionary and keeps keys absent from the
    ///     additions.
    /// </summary>
    [Fact]
    public void MergeOverwritesExistingKeysByDefault()
    {
        Dictionary<string, int> source = new() { ["a"] = 1, ["b"] = 2 };
        Dictionary<string, int> additions = new() { ["b"] = 20, ["c"] = 3 };

        Dictionary<string, int> result = source.Merge(additions);

        Assert.Same(source, result);
        Assert.Equal(1, result["a"]);
        Assert.Equal(20, result["b"]);
        Assert.Equal(3, result["c"]);
    }

    /// <summary>
    ///     A merge with duplicate protection can still insert keys absent from the source.
    /// </summary>
    [Fact]
    public void MergeWithOverwriteFalseAddsNewKeysWithoutTouchingExisting()
    {
        Dictionary<string, int> source = new() { ["a"] = 1 };
        Dictionary<string, int> additions = new() { ["b"] = 2 };

        Dictionary<string, int> result = source.Merge(additions, false);

        Assert.Equal(1, result["a"]);
        Assert.Equal(2, result["b"]);
    }

    /// <summary>
    ///     A duplicate is an error when overwrite is disabled, so callers can detect the
    ///     conflict.
    /// </summary>
    [Fact]
    public void MergeWithOverwriteFalseThrowsWhenKeyAlreadyExists()
    {
        Dictionary<string, int> source = new() { ["a"] = 1 };
        Dictionary<string, int> additions = new() { ["a"] = 2 };

        Assert.Throws<ArgumentException>(() => source.Merge(additions, false));
    }

    /// <summary>
    ///     Empty additions preserve the source entry and introduce no others.
    /// </summary>
    [Fact]
    public void MergeWithEmptyAdditionsReturnsSourceUnchanged()
    {
        Dictionary<string, int> source = new() { ["a"] = 1 };

        Dictionary<string, int> result = source.Merge([]);

        Assert.Single(result);
        Assert.Equal(1, result["a"]);
    }

    /// <summary>
    ///     A missing dictionary is represented by the literal <c>null</c>.
    /// </summary>
    [Fact]
    public void ToConsoleStringOnNullReturnsLiteralNull()
    {
        Dictionary<string, int> instance = null;

        Assert.Equal("null", instance.ToConsoleString());
    }

    /// <summary>
    ///     <c>ToStringValueObjectExtension.DictionaryToString</c> reads the dictionary through the
    ///     non-generic <see cref="System.Collections.IDictionary" />, so a dictionary whose key and value
    ///     types are not <see cref="object" /> still renders its entries.
    /// </summary>
    [Fact]
    public void ToConsoleStringOnPopulatedDictionaryRendersItsEntries()
    {
        Dictionary<string, int> instance = new() { ["a"] = 1 };

        string result = instance.ToConsoleString();

        Assert.Equal("{a:1}", result);
    }
}
