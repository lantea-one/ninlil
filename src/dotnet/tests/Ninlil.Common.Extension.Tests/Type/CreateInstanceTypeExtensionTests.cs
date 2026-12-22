using Ninlil.Common.Extension.Tests.TestSupport;
using Ninlil.Common.Extension.Type;

// Define our namespace.
namespace Ninlil.Common.Extension.Tests.Type;

/// <summary>
///     These tests cover <see cref="CreateInstanceTypeExtension" /> with the sample types in
///     <c>TestSupport</c>: parameterless construction, value types, types without a parameterless
///     constructor (which give null) and constructor arguments.
/// </summary>
public class CreateInstanceTypeExtensionTests
{
    /// <summary>
    ///     Creates a model through its parameterless constructor with its default property values.
    /// </summary>
    [Fact]
    public void CreateInstanceOnTypeWithParameterlessConstructorReturnsNewInstance()
    {
        SampleModel result = typeof(SampleModel).CreateInstance();

        Assert.NotNull(result);
        Assert.Null(result.Name);
    }

    /// <summary>Produces a boxed default value for an integer.</summary>
    [Fact]
    public void CreateInstanceOnValueTypeReturnsDefaultValue()
    {
        int result = typeof(int).CreateInstance();

        Assert.Equal(0, result);
    }

    /// <summary>
    ///     Returns null when a reference type requires constructor arguments and none are supplied.
    /// </summary>
    [Fact]
    public void CreateInstanceOnTypeWithoutParameterlessConstructorReturnsNull()
    {
        object result = typeof(SampleModelWithRequiredConstructorArgument).CreateInstance();

        Assert.Null(result);
    }

    /// <summary>Passes the integer seed to the constructor selected by argument type.</summary>
    [Fact]
    public void CreateInstanceWithConstructorArgumentsUsesMatchingConstructor()
    {
        SampleModelWithRequiredConstructorArgument result =
            typeof(SampleModelWithRequiredConstructorArgument).CreateInstance(42);

        Assert.Equal(42, result.Seed);
    }

    /// <summary>
    ///     Returns a populated type parameter when calling the parameterless constructor.
    /// </summary>
    [Fact]
    public void CreateInstanceGenericOnTypeWithParameterlessConstructorReturnsTypedInstance()
    {
        SampleModel result = typeof(SampleModel).CreateInstance<SampleModel>();

        Assert.NotNull(result);
    }

    /// <summary>
    ///     Passes the seed through the typed overload for constructors that require arguments.
    /// </summary>
    [Fact]
    public void CreateInstanceGenericWithConstructorArgumentsReturnsTypedInstance()
    {
        SampleModelWithRequiredConstructorArgument result =
            typeof(SampleModelWithRequiredConstructorArgument).CreateInstance<SampleModelWithRequiredConstructorArgument>(
                7
            );

        Assert.Equal(7, result.Seed);
    }
}
