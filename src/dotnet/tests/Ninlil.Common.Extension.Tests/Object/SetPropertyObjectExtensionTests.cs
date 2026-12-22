using Ninlil.Common.Extension.Object;
using Ninlil.Common.Extension.Tests.TestSupport;

// Define our namespace.
namespace Ninlil.Common.Extension.Tests.Object;

/// <summary>
///     These tests set properties on the <c>SampleModel</c> test type through
///     <see cref="SetPropertyObjectExtension" />, by name and by selector, and check the exceptions
///     for null, empty, unknown and read-only property names.
/// </summary>
public class SetPropertyObjectExtensionTests
{
    /// <summary>
    ///     Mutates the supplied model and returns the same instance for fluent calls.
    /// </summary>
    [Fact]
    public void SetPropertyByNameSetsTheValueAndReturnsTheInstance()
    {
        SampleModel instance = new();

        SampleModel result = instance.SetProperty(nameof(SampleModel.Name), "hello");

        Assert.Same(instance, result);
        Assert.Equal("hello", result.Name);
    }

    /// <summary>Ignores surrounding whitespace when resolving the property name.</summary>
    [Fact]
    public void SetPropertyByNameTrimsTheProvidedPropertyName()
    {
        SampleModel instance = new();

        instance.SetProperty("  Name  ", "trimmed-name");

        Assert.Equal("trimmed-name", instance.Name);
    }

    /// <summary>Reports a null property name as an argument-null error.</summary>
    [Fact]
    public void SetPropertyByNameThrowsForNullPropertyName()
    {
        SampleModel instance = new();

        // ArgumentException.ThrowIfNullOrEmpty throws ArgumentNullException for null and
        // ArgumentException for an empty string (see the next test).
        Assert.Throws<ArgumentNullException>(() => instance.SetProperty((string)null, "value"));
    }

    /// <summary>Reports an empty property name as an argument error.</summary>
    [Fact]
    public void SetPropertyByNameThrowsForEmptyPropertyName()
    {
        SampleModel instance = new();

        Assert.Throws<ArgumentException>(() => instance.SetProperty("", "value"));
    }

    /// <summary>
    ///     Reports a missing property as an argument-null error even when its requested name is
    ///     nonempty.
    /// </summary>
    [Fact]
    public void SetPropertyByNameThrowsForUnknownPropertyName()
    {
        SampleModel instance = new();

        Assert.Throws<ArgumentNullException>(() => instance.SetProperty("DoesNotExist", "value"));
    }

    /// <summary>Rejects a get-only property rather than silently discarding the value.</summary>
    [Fact]
    public void SetPropertyByNameThrowsForReadOnlyProperty()
    {
        SampleModel instance = new();

        Assert.Throws<ArgumentException>(() =>
            instance.SetProperty(nameof(SampleModel.FixedValue), "new-value")
        );
    }

    /// <summary>Uses the selected numeric property and returns the mutated instance.</summary>
    [Fact]
    public void SetPropertyBySelectorSetsTheValueAndReturnsTheInstance()
    {
        SampleModel instance = new();

        SampleModel result = instance.SetProperty(m => m.Number, 42);

        Assert.Same(instance, result);
        Assert.Equal(42, result.Number);
    }
}
