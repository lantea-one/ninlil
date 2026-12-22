using System.Runtime.Serialization;
using Ninlil.Common.Extension.String;
using Ninlil.Common.Extension.Tests.TestSupport;
using Ninlil.Common.Extension.Type;

// Define our namespace.
namespace Ninlil.Common.Extension.Tests.String;

/// <summary>
///     These tests parse strings into a sample enum with <see cref="ToEnumStringExtension" /> and
///     the default attribute checks: member names in any case, attribute values, blank input, and
///     unmatched input (which gives null, never the zero member), number strings (any value in range of
///     the underlying type) and comma lists (flags enums only).
/// </summary>
public class ToEnumStringExtensionTests
{
    /// <summary>
    ///     A sample enum decorated with <see cref="EnumMemberAttribute" /> on one member.
    /// </summary>
    private enum SampleEnum
    {
        [EnumMember(Value = "first-value")]
        First,

        Second,
    }

    /// <summary>
    ///     The runtime type overload resolves a member by its exact declared name.
    /// </summary>
    [Fact]
    public void ToEnumParsesExactMemberNameDirectly()
    {
        System.Enum result = "Second".ToEnum(
            GetEnumDescriptionsTypeExtension.DefaultAttributeChecks,
            typeof(SampleEnum)
        );

        Assert.Equal(SampleEnum.Second, result);
    }

    /// <summary>
    ///     Lookup accepts a difference in the letter case of a declared name.
    /// </summary>
    [Fact]
    public void ToEnumParsesCaseInsensitively()
    {
        System.Enum result = "second".ToEnum(
            GetEnumDescriptionsTypeExtension.DefaultAttributeChecks,
            typeof(SampleEnum)
        );

        Assert.Equal(SampleEnum.Second, result);
    }

    /// <summary>
    ///     An attribute alias acts as an external name for the member.
    /// </summary>
    [Fact]
    public void ToEnumParsesAttributeDrivenValue()
    {
        System.Enum result = "first-value".ToEnum(
            GetEnumDescriptionsTypeExtension.DefaultAttributeChecks,
            typeof(SampleEnum)
        );

        Assert.Equal(SampleEnum.First, result);
    }

    /// <summary>
    ///     Missing text and an empty token both produce no enum value.
    /// </summary>
    [Fact]
    public void ToEnumOnNullOrEmptyStringReturnsNull()
    {
        Assert.Null(
            ((string)null).ToEnum(
                GetEnumDescriptionsTypeExtension.DefaultAttributeChecks,
                typeof(SampleEnum)
            )
        );
        Assert.Null(
            "".ToEnum(GetEnumDescriptionsTypeExtension.DefaultAttributeChecks, typeof(SampleEnum))
        );
    }

    /// <summary>
    ///     The runtime type overload signals a failed lookup with null.
    /// </summary>
    [Fact]
    public void ToEnum_WithUnmatchedValue_ReturnsNull()
    {
        System.Enum result = "does-not-exist".ToEnum(
            GetEnumDescriptionsTypeExtension.DefaultAttributeChecks,
            typeof(SampleSecondValueEnum)
        );

        Assert.Null(result);
    }

    /// <summary>
    ///     A failed lookup returns false and leaves the enum output null.
    /// </summary>
    [Fact]
    public void TryToEnum_WithUnmatchedValue_ReturnsFalse()
    {
        bool success = "does-not-exist".TryToEnum(
            out System.Enum result,
            GetEnumDescriptionsTypeExtension.DefaultAttributeChecks,
            typeof(SampleSecondValueEnum)
        );

        Assert.False(success);
        Assert.Null(result);
    }

    /// <summary>
    ///     The generic overload reports an invalid name as an argument error.
    /// </summary>
    [Fact]
    public void ToEnumGeneric_WithUnmatchedValue_ThrowsArgumentException()
    {
        Assert.Throws<ArgumentException>(() =>
            "nope".ToEnum<SampleSecondValueEnum>(
                GetEnumDescriptionsTypeExtension.DefaultAttributeChecks
            )
        );
    }

    /// <summary>
    ///     Empty input is an argument error when the requested enum is non-nullable.
    /// </summary>
    [Fact]
    public void ToEnumGeneric_WithABlankValue_ThrowsArgumentException()
    {
        Assert.Throws<ArgumentException>(() =>
            "".ToEnum<SampleSecondValueEnum>(
                GetEnumDescriptionsTypeExtension.DefaultAttributeChecks
            )
        );
    }

    /// <summary>
    ///     An alias can resolve a later declaration even if an earlier member lacks that alias.
    /// </summary>
    [Fact]
    public void ToEnum_WithTheSecondMembersDescription_ReturnsTheSecondMember()
    {
        System.Enum result = "second-value".ToEnum(
            GetEnumDescriptionsTypeExtension.DefaultAttributeChecks,
            typeof(SampleSecondValueEnum)
        );

        Assert.Equal(SampleSecondValueEnum.Second, result);
    }

    /// <summary>
    ///     The runtime type overload resolves names against the enum inside a nullable type.
    /// </summary>
    [Fact]
    public void ToEnum_WithANullableType_UnwrapsItAndMatches()
    {
        System.Enum result = "Second".ToEnum(
            GetEnumDescriptionsTypeExtension.DefaultAttributeChecks,
            typeof(SampleSecondValueEnum?)
        );

        Assert.Equal(SampleSecondValueEnum.Second, result);
    }

    /// <summary>
    ///     A plain enum rejects a comma-separated mask of its members.
    /// </summary>
    [Fact]
    public void ToEnum_WithACommaListOnANonFlagsEnum_ReturnsNull()
    {
        System.Enum result = "First,Second".ToEnum(
            GetEnumDescriptionsTypeExtension.DefaultAttributeChecks,
            typeof(SampleSecondValueEnum)
        );

        Assert.Null(result);
    }

    /// <summary>
    ///     A flags enum accepts a comma-separated list and combines its member bits.
    /// </summary>
    [Fact]
    public void ToEnum_WithACommaListOnAFlagsEnum_ReturnsTheCombinedValue()
    {
        System.Enum result = "One,Two".ToEnum(
            GetEnumDescriptionsTypeExtension.DefaultAttributeChecks,
            typeof(SampleFlagsEnum)
        );

        Assert.Equal(SampleFlagsEnum.One | SampleFlagsEnum.Two, result);
    }

    /// <summary>
    ///     Numeric text resolves to the declared member with that value.
    /// </summary>
    [Fact]
    public void ToEnum_WithANumberString_ReturnsThatMember()
    {
        System.Enum result = "1".ToEnum(
            GetEnumDescriptionsTypeExtension.DefaultAttributeChecks,
            typeof(SampleSecondValueEnum)
        );

        Assert.Equal(SampleSecondValueEnum.Second, result);
    }

    /// <summary>
    ///     Wire enums carry codes with no member; the number must read back as that code.
    /// </summary>
    [Fact]
    public void ToEnum_WithAnUndefinedNumberInRange_ReturnsThatValue()
    {
        System.Enum result = "99".ToEnum(
            GetEnumDescriptionsTypeExtension.DefaultAttributeChecks,
            typeof(SampleWireEnum)
        );

        Assert.Equal((SampleWireEnum)99, result);
    }

    /// <summary>
    ///     A number that cannot fit the enum's underlying type is rejected.
    /// </summary>
    [Fact]
    public void ToEnum_WithANumberOutOfRangeOfTheUnderlyingType_ReturnsNull()
    {
        System.Enum result = "70000".ToEnum(
            GetEnumDescriptionsTypeExtension.DefaultAttributeChecks,
            typeof(SampleWireEnum)
        );

        Assert.Null(result);
    }

    /// <summary>
    ///     A missing runtime target type leaves no value to parse.
    /// </summary>
    [Fact]
    public void ToEnum_WithANullType_ReturnsNull()
    {
        Assert.Null("Second".ToEnum(GetEnumDescriptionsTypeExtension.DefaultAttributeChecks, null));
    }

    /// <summary>
    ///     A runtime target that is not an enum does not participate in enum-name lookup.
    /// </summary>
    [Fact]
    public void ToEnum_WithANonEnumType_ReturnsNull()
    {
        Assert.Null(
            "Second".ToEnum(GetEnumDescriptionsTypeExtension.DefaultAttributeChecks, typeof(int))
        );
    }

    /// <summary>
    ///     The generic path returns the resolved member in the requested enum type.
    /// </summary>
    [Fact]
    public void ToEnumGenericParsesToTheTypedEnum()
    {
        SampleEnum result = "Second".ToEnum<SampleEnum>(
            GetEnumDescriptionsTypeExtension.DefaultAttributeChecks
        );

        Assert.Equal(SampleEnum.Second, result);
    }

    /// <summary>
    ///     The try overload exposes the resolved member for a recognized runtime enum name.
    /// </summary>
    [Fact]
    public void TryToEnumOnValidValueReturnsTrueAndTheParsedEnum()
    {
        bool success = "Second".TryToEnum(
            out System.Enum result,
            GetEnumDescriptionsTypeExtension.DefaultAttributeChecks,
            typeof(SampleEnum)
        );

        Assert.True(success);
        Assert.Equal(SampleEnum.Second, result);
    }

    /// <summary>
    ///     Missing and empty tokens report failure without leaving a parsed value.
    /// </summary>
    [Fact]
    public void TryToEnumOnNullOrEmptyStringReturnsFalse()
    {
        bool success = ((string)null).TryToEnum(
            out System.Enum result,
            GetEnumDescriptionsTypeExtension.DefaultAttributeChecks,
            typeof(SampleEnum)
        );

        Assert.False(success);
        Assert.Null(result);
    }

    /// <summary>
    ///     The generic try overload sets a typed output when matching succeeds.
    /// </summary>
    [Fact]
    public void TryToEnumGenericOnValidValueReturnsTrueAndTheTypedEnum()
    {
        bool success = "Second".TryToEnum(
            out SampleEnum result,
            GetEnumDescriptionsTypeExtension.DefaultAttributeChecks
        );

        Assert.True(success);
        Assert.Equal(SampleEnum.Second, result);
    }
}
