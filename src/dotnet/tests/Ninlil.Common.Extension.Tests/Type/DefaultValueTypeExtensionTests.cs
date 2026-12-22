using Ninlil.Common.Extension.Type;

// Define our namespace.
namespace Ninlil.Common.Extension.Tests.Type;

/// <summary>
///     These tests check the default value <see cref="DefaultValueTypeExtension" /> returns for
///     value, reference and nullable types, through both overloads.
/// </summary>
public class DefaultValueTypeExtensionTests
{
    /// <summary>Represents the default integer as a boxed zero.</summary>
    [Fact]
    public void GetDefaultValueOnIntReturnsZero()
    {
        Assert.Equal(0, typeof(int).GetDefaultValue());
    }

    /// <summary>Represents the default Boolean as a boxed false value.</summary>
    [Fact]
    public void GetDefaultValueOnBoolReturnsFalse()
    {
        Assert.Equal(false, typeof(bool).GetDefaultValue());
    }

    /// <summary>Keeps null as the default for the string reference type.</summary>
    [Fact]
    public void GetDefaultValueOnStringReturnsNull()
    {
        Assert.Null(typeof(string).GetDefaultValue());
    }

    /// <summary>
    ///     Keeps null as the default for a nullable integer instead of boxing zero.
    /// </summary>
    [Fact]
    public void GetDefaultValueOnNullableIntReturnsNull()
    {
        Assert.Null(typeof(int?).GetDefaultValue());
    }

    /// <summary>Returns a zero-initialized GUID value.</summary>
    [Fact]
    public void GetDefaultValueOnGuidReturnsEmptyGuid()
    {
        Assert.Equal(Guid.Empty, typeof(Guid).GetDefaultValue());
    }

    /// <summary>Returns the integer default through the typed overload.</summary>
    [Fact]
    public void GetDefaultValueGenericOnIntReturnsZero()
    {
        Assert.Equal(0, typeof(int).GetDefaultValue<int>());
    }

    /// <summary>Returns the null string default through the typed overload.</summary>
    [Fact]
    public void GetDefaultValueGenericOnStringReturnsNull()
    {
        Assert.Null(typeof(string).GetDefaultValue<string>());
    }
}
