using Ninlil.Common.Extension.Type;

// Define our namespace.
namespace Ninlil.Common.Extension.Tests.Type;

/// <summary>
///     These tests call <see cref="EnumerableTypeExtension.GetEnumerableElementType" /> on arrays,
///     lists, <see cref="IEnumerable{T}" /> and a scalar type.
/// </summary>
public class EnumerableTypeExtensionTests
{
    /// <summary>Reads the element type from the array shape.</summary>
    [Fact]
    public void GetEnumerableElementTypeReturnsElementTypeForArray()
    {
        Assert.Equal(typeof(int), typeof(int[]).GetEnumerableElementType());
    }

    /// <summary>Finds a list's element type through its enumerable interface.</summary>
    [Fact]
    public void GetEnumerableElementTypeReturnsElementTypeForList()
    {
        Assert.Equal(typeof(string), typeof(List<string>).GetEnumerableElementType());
    }

    /// <summary>Handles an enumerable interface supplied directly as the input type.</summary>
    [Fact]
    public void GetEnumerableElementTypeReturnsElementTypeForIEnumerable()
    {
        Assert.Equal(typeof(bool), typeof(IEnumerable<bool>).GetEnumerableElementType());
    }

    /// <summary>Returns null when a scalar exposes no enumerable element type.</summary>
    [Fact]
    public void GetEnumerableElementTypeReturnsNullForNonEnumerableType()
    {
        Assert.Null(typeof(int).GetEnumerableElementType());
    }
}
