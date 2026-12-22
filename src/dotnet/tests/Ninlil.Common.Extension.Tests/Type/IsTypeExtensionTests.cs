using Ninlil.Common.Extension.Type;

// Define our namespace.
namespace Ninlil.Common.Extension.Tests.Type;

/// <summary>
///     These tests run each <see cref="IsTypeExtension" /> check against matching and non-matching
///     types. The <c>...ReturnsFalseForObject</c> tests guard against checks that test
///     assignability the wrong way round, which is true for <see cref="object" />.
/// </summary>
public class IsTypeExtensionTests
{
    /// <summary>Rejects the root reference type as a list.</summary>
    [Fact]
    public void IsListReturnsFalseForObject()
    {
        Assert.False(typeof(object).IsList());
    }

    /// <summary>Rejects the root reference type as a dictionary.</summary>
    [Fact]
    public void IsDictionaryReturnsFalseForObject()
    {
        Assert.False(typeof(object).IsDictionary());
    }

    /// <summary>Rejects the root reference type from the supported enumerable shapes.</summary>
    [Fact]
    public void IsEnumerableTypeReturnsFalseForObject()
    {
        Assert.False(typeof(object).IsEnumerableType());
    }

    /// <summary>Recognizes an array without requiring an element-type argument.</summary>
    [Fact]
    public void IsArrayReturnsTrueForAnyArray()
    {
        Assert.True(typeof(int[]).IsArray());
    }

    /// <summary>
    ///     Distinguishes arrays from lists even when both contain the same element type.
    /// </summary>
    [Fact]
    public void IsArrayReturnsFalseForNonArray()
    {
        Assert.False(typeof(List<int>).IsArray());
    }

    /// <summary>
    ///     Requires the runtime element type to match the type supplied by the caller.
    /// </summary>
    [Fact]
    public void IsArrayWithElementTypeMatchesOnlyThatElementType()
    {
        Assert.True(typeof(int[]).IsArray(typeof(int)));
        Assert.False(typeof(int[]).IsArray(typeof(string)));
    }

    /// <summary>Checks the array element type against the generic argument.</summary>
    [Fact]
    public void IsArrayGenericMatchesElementTypeParameter()
    {
        Assert.True(typeof(string[]).IsArray<string>());
        Assert.False(typeof(string[]).IsArray<int>());
    }

    /// <summary>Recognizes an array of pairs by the pair's key and value types.</summary>
    [Fact]
    public void IsArrayGenericKeyValuePairMatchesArrayOfThatKeyValuePair()
    {
        Assert.True(typeof(KeyValuePair<string, int>[]).IsArray<string, int>());
    }

    /// <summary>Accepts the Boolean type and excludes integral types.</summary>
    [Fact]
    public void IsBooleanMatchesOnlyBoolType()
    {
        Assert.True(typeof(bool).IsBoolean());
        Assert.False(typeof(int).IsBoolean());
    }

    /// <summary>Recognizes a concrete generic dictionary as a dictionary shape.</summary>
    [Fact]
    public void IsDictionaryReturnsTrueForDictionaryType()
    {
        Assert.True(typeof(Dictionary<string, int>).IsDictionary());
    }

    /// <summary>
    ///     Recognizes the dictionary interface without requiring a concrete implementation.
    /// </summary>
    [Fact]
    public void IsDictionaryReturnsTrueForIDictionaryInterface()
    {
        Assert.True(typeof(IDictionary<string, int>).IsDictionary());
    }

    /// <summary>Keeps lists distinct from dictionaries.</summary>
    [Fact]
    public void IsDictionaryReturnsFalseForList()
    {
        Assert.False(typeof(List<int>).IsDictionary());
    }

    /// <summary>Requires key and value type arguments to match in order.</summary>
    [Fact]
    public void IsDictionaryWithKeyAndValueTypeMatchesExactGenericArguments()
    {
        Assert.True(typeof(Dictionary<string, int>).IsDictionary(typeof(string), typeof(int)));
        Assert.False(typeof(Dictionary<string, int>).IsDictionary(typeof(int), typeof(string)));
    }

    /// <summary>
    ///     Rejects a generic dictionary check when the caller swaps the key and value types.
    /// </summary>
    [Fact]
    public void IsDictionaryGenericMatchesKeyAndValueTypeParameters()
    {
        Assert.True(typeof(Dictionary<string, int>).IsDictionary<string, int>());
        Assert.False(typeof(Dictionary<string, int>).IsDictionary<int, string>());
    }

    /// <summary>Recognizes a closed generic enumerable interface.</summary>
    [Fact]
    public void IsEnumerableReturnsTrueForIEnumerableOfT()
    {
        Assert.True(typeof(IEnumerable<int>).IsEnumerable());
    }

    /// <summary>
    ///     Requires an exact element type when the caller supplies an expected type.
    /// </summary>
    [Fact]
    public void IsEnumerableWithValueTypeMatchesExactElementType()
    {
        Assert.True(typeof(IEnumerable<int>).IsEnumerable(typeof(int)));
        Assert.False(typeof(IEnumerable<int>).IsEnumerable(typeof(string)));
    }

    /// <summary>Checks the enumerable's element type using the generic overload.</summary>
    [Fact]
    public void IsEnumerableGenericMatchesElementTypeParameter()
    {
        Assert.True(typeof(IEnumerable<string>).IsEnumerable<string>());
    }

    /// <summary>Recognizes a sequence of pairs using the expected key and value types.</summary>
    [Fact]
    public void IsEnumerableGenericKeyValuePairMatchesEnumerableOfThatPair()
    {
        Assert.True(typeof(IEnumerable<KeyValuePair<string, int>>).IsEnumerable<string, int>());
    }

    /// <summary>
    ///     Includes arrays, lists, dictionaries and generic enumerable interfaces in the broad
    ///     check.
    /// </summary>
    [Fact]
    public void IsEnumerableTypeReturnsTrueForArrayListDictionaryCollectionAndEnumerable()
    {
        Assert.True(typeof(int[]).IsEnumerableType());
        Assert.True(typeof(List<int>).IsEnumerableType());
        Assert.True(typeof(Dictionary<string, int>).IsEnumerableType());
        Assert.True(typeof(IEnumerable<int>).IsEnumerableType());
    }

    /// <summary>Allows callers to exclude dictionaries from the broad enumerable check.</summary>
    [Fact]
    public void IsEnumerableTypeReturnsFalseForADictionaryWhenExcludingDictionaries()
    {
        Assert.False(typeof(Dictionary<string, int>).IsEnumerableType(false));
    }

    /// <summary>
    ///     Treats integers and strings as scalar inputs to the enumerable classifier.
    /// </summary>
    [Fact]
    public void IsEnumerableTypeReturnsFalseForAPlainScalarType()
    {
        Assert.False(typeof(int).IsEnumerableType());
        Assert.False(typeof(string).IsEnumerableType());
    }

    /// <summary>Recognizes a closed generic key-value pair.</summary>
    [Fact]
    public void IsKeyValuePairReturnsTrueForKeyValuePairType()
    {
        Assert.True(typeof(KeyValuePair<string, int>).IsKeyValuePair());
    }

    /// <summary>
    ///     Distinguishes the dictionary type from the individual pairs it contains.
    /// </summary>
    [Fact]
    public void IsKeyValuePairReturnsFalseForNonKeyValuePairType()
    {
        Assert.False(typeof(Dictionary<string, int>).IsKeyValuePair());
    }

    /// <summary>Requires the pair's runtime key and value types to match in order.</summary>
    [Fact]
    public void IsKeyValuePairWithKeyAndValueTypeMatchesExactGenericArguments()
    {
        Assert.True(typeof(KeyValuePair<string, int>).IsKeyValuePair(typeof(string), typeof(int)));
        Assert.False(typeof(KeyValuePair<string, int>).IsKeyValuePair(typeof(int), typeof(string)));
    }

    /// <summary>Checks pair argument types through the generic overload.</summary>
    [Fact]
    public void IsKeyValuePairGenericMatchesKeyAndValueTypeParameters()
    {
        Assert.True(typeof(KeyValuePair<string, int>).IsKeyValuePair<string, int>());
    }

    /// <summary>Recognizes both the concrete list and its generic interface.</summary>
    [Fact]
    public void IsListReturnsTrueForListAndIListTypes()
    {
        Assert.True(typeof(List<int>).IsList());
        Assert.True(typeof(IList<int>).IsList());
    }

    /// <summary>Keeps dictionaries out of the list-specific check.</summary>
    [Fact]
    public void IsListReturnsFalseForDictionary()
    {
        Assert.False(typeof(Dictionary<string, int>).IsList());
    }

    /// <summary>Accepts a list only when its element type matches the requested type.</summary>
    [Fact]
    public void IsListWithValueTypeMatchesExactElementType()
    {
        Assert.True(typeof(List<int>).IsList(typeof(int)));
        Assert.False(typeof(List<int>).IsList(typeof(string)));
    }

    /// <summary>Checks the list's element type through the generic overload.</summary>
    [Fact]
    public void IsListGenericMatchesElementTypeParameter()
    {
        Assert.True(typeof(List<string>).IsList<string>());
    }

    /// <summary>Recognizes a list of pairs using the expected key and value types.</summary>
    [Fact]
    public void IsListGenericKeyValuePairMatchesListOfThatPair()
    {
        Assert.True(typeof(List<KeyValuePair<string, int>>).IsList<string, int>());
    }

    /// <summary>Treats a reference type as capable of representing null.</summary>
    [Fact]
    public void IsNullableReturnsTrueForReferenceType()
    {
        Assert.True(typeof(string).IsNullable());
    }

    /// <summary>Recognizes the nullable wrapper around an integer.</summary>
    [Fact]
    public void IsNullableReturnsTrueForNullableValueType()
    {
        Assert.True(typeof(int?).IsNullable());
    }

    /// <summary>Excludes a plain integer from types that can represent null.</summary>
    [Fact]
    public void IsNullableReturnsFalseForNonNullableValueType()
    {
        Assert.False(typeof(int).IsNullable());
    }

    /// <summary>
    ///     Treats common scalar types as primitive, including types outside the CLR primitive set.
    /// </summary>
    /// <param name="type">A scalar type the classifier recognizes as primitive.</param>
    [Theory]
    [InlineData(typeof(int))]
    [InlineData(typeof(string))]
    [InlineData(typeof(decimal))]
    [InlineData(typeof(DateTime))]
    [InlineData(typeof(DateTimeOffset))]
    [InlineData(typeof(TimeSpan))]
    [InlineData(typeof(Guid))]
    public void IsPrimitiveReturnsTrueForKnownPrimitiveLikeTypes(System.Type type)
    {
        Assert.True(type.IsPrimitive());
    }

    /// <summary>Keeps collection classes outside the primitive set.</summary>
    [Fact]
    public void IsPrimitiveReturnsFalseForAPlainClass()
    {
        Assert.False(typeof(List<int>).IsPrimitive());
    }

    /// <summary>
    ///     <c>IsTuple</c> compares <c>GetGenericTypeDefinition()</c> against every one- to
    ///     eight-element <c>Tuple&lt;...&gt;</c> definition, so it recognizes every tuple arity.
    /// </summary>
    [Fact]
    public void IsTupleReturnsTrueForEveryTupleArity()
    {
        Assert.True(typeof(Tuple<int>).IsTuple());
        Assert.True(typeof(Tuple<int, string>).IsTuple());
        Assert.True(typeof(Tuple<int, string, bool>).IsTuple());
        Assert.True(typeof(Tuple<int, int, int, int, int, int, int, Tuple<int>>).IsTuple());
    }

    /// <summary>
    ///     Recognizes representative value tuple shapes with one, two and three elements.
    /// </summary>
    [Fact]
    public void IsTupleReturnsTrueForEveryValueTupleArity()
    {
        Assert.True(typeof(ValueTuple<int>).IsTuple());
        Assert.True(typeof(ValueTuple<int, string>).IsTuple());
        Assert.True(typeof(ValueTuple<int, string, bool>).IsTuple());
    }

    /// <summary>Rejects a generic collection that is outside the tuple family.</summary>
    [Fact]
    public void IsTupleReturnsFalseForANonTupleType()
    {
        Assert.False(typeof(List<int>).IsTuple());
    }
}
