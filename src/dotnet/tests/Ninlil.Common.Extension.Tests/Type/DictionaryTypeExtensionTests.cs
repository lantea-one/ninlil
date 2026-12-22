using Ninlil.Common.Extension.Type;

// Define our namespace.
namespace Ninlil.Common.Extension.Tests.Type;

/// <summary>
///     These tests call <see cref="DictionaryTypeExtension" /> on dictionary and non-dictionary
///     types and check the key and value types it reports.
/// </summary>
public class DictionaryTypeExtensionTests
{
    /// <summary>Reads the first type argument as the key type.</summary>
    [Fact]
    public void GetDictionaryKeyTypeReturnsTheKeyType()
    {
        Assert.Equal(typeof(string), typeof(Dictionary<string, int>).GetDictionaryKeyType());
    }

    /// <summary>Reads the second type argument as the value type.</summary>
    [Fact]
    public void GetDictionaryValueTypeReturnsTheValueType()
    {
        Assert.Equal(typeof(int), typeof(Dictionary<string, int>).GetDictionaryValueType());
    }

    /// <summary>
    ///     Ignores the generic element type of a list when looking for a dictionary key.
    /// </summary>
    [Fact]
    public void GetDictionaryKeyTypeReturnsNullForNonDictionaryType()
    {
        Assert.Null(typeof(List<int>).GetDictionaryKeyType());
    }

    /// <summary>
    ///     Ignores the generic element type of a list when looking for a dictionary value.
    /// </summary>
    [Fact]
    public void GetDictionaryValueTypeReturnsNullForNonDictionaryType()
    {
        Assert.Null(typeof(List<int>).GetDictionaryValueType());
    }
}
