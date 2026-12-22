using Ninlil.Common.Extension.Object;
using Ninlil.Common.Extension.Tests.TestSupport;

// Define our namespace.
namespace Ninlil.Common.Extension.Tests.Object;

/// <summary>
///     These tests trim string properties on the <c>SampleModel</c> test type through
///     <see cref="TrimPropertyObjectExtension" />, by name and by selector, including the null
///     fallback value and the exceptions for invalid property names.
/// </summary>
public class TrimPropertyObjectExtensionTests
{
    /// <summary>
    ///     Replaces the padded property value with its surrounding whitespace removed.
    /// </summary>
    [Fact]
    public void TrimPropertyByNameTrimsTheCurrentValue()
    {
        SampleModel instance = new() { Name = "  padded  " };

        TrimPropertyObjectExtension.TrimProperty(instance, nameof(SampleModel.Name));

        Assert.Equal("padded", instance.Name);
    }

    /// <summary>Applies the fallback to both null and empty property values.</summary>
    [Fact]
    public void TrimPropertyByNameUsesDefaultValueWhenCurrentValueIsNullOrEmpty()
    {
        SampleModel instance = new() { Name = null };

        TrimPropertyObjectExtension.TrimProperty(instance, nameof(SampleModel.Name), "fallback");

        Assert.Equal("fallback", instance.Name);

        SampleModel empty = new() { Name = "" };
        TrimPropertyObjectExtension.TrimProperty(empty, nameof(SampleModel.Name), "fallback");
        Assert.Equal("fallback", empty.Name);
    }

    /// <summary>
    ///     Applies the fallback after trimming a value composed entirely of whitespace.
    /// </summary>
    [Fact]
    public void TrimPropertyByNameUsesDefaultValueWhenCurrentValueIsOnlyWhitespace()
    {
        SampleModel instance = new() { Name = "   " };

        TrimPropertyObjectExtension.TrimProperty(instance, nameof(SampleModel.Name), "fallback");

        Assert.Equal("fallback", instance.Name);
    }

    /// <summary>
    ///     Keeps the empty result when trimming whitespace and no fallback is supplied.
    /// </summary>
    [Fact]
    public void TrimPropertyByNameWithoutADefaultTurnsWhitespaceIntoAnEmptyString()
    {
        SampleModel instance = new() { Name = "   " };

        TrimPropertyObjectExtension.TrimProperty(instance, nameof(SampleModel.Name));

        Assert.Equal(string.Empty, instance.Name);
    }

    /// <summary>Preserves a null property when no fallback is supplied.</summary>
    [Fact]
    public void TrimPropertyByNameWithoutADefaultLeavesNullAsNull()
    {
        SampleModel instance = new() { Name = null };

        TrimPropertyObjectExtension.TrimProperty(instance, nameof(SampleModel.Name));

        Assert.Null(instance.Name);
    }

    /// <summary>
    ///     Trims and retains a nonblank value even when the caller supplies a fallback.
    /// </summary>
    [Fact]
    public void TrimPropertyByNameKeepsANonBlankValueEvenWhenADefaultIsGiven()
    {
        SampleModel instance = new() { Name = "  kept  " };

        TrimPropertyObjectExtension.TrimProperty(instance, nameof(SampleModel.Name), "fallback");

        Assert.Equal("kept", instance.Name);
    }

    /// <summary>Treats a null property name as a missing argument.</summary>
    [Fact]
    public void TrimPropertyByNameThrowsForNullPropertyName()
    {
        SampleModel instance = new();

        // ArgumentException.ThrowIfNullOrEmpty throws ArgumentNullException for null and
        // ArgumentException for an empty string (see the next test).
        Assert.Throws<ArgumentNullException>(() =>
            TrimPropertyObjectExtension.TrimProperty(instance, (string)null)
        );
    }

    /// <summary>Rejects an empty property name as an invalid argument.</summary>
    [Fact]
    public void TrimPropertyByNameThrowsForEmptyPropertyName()
    {
        SampleModel instance = new();

        Assert.Throws<ArgumentException>(() =>
            TrimPropertyObjectExtension.TrimProperty(instance, "")
        );
    }

    /// <summary>Reports a missing property as an argument-null error.</summary>
    [Fact]
    public void TrimPropertyByNameThrowsForUnknownPropertyName()
    {
        SampleModel instance = new();

        Assert.Throws<ArgumentNullException>(() =>
            TrimPropertyObjectExtension.TrimProperty(instance, "DoesNotExist")
        );
    }

    /// <summary>Rejects a numeric property before attempting to trim it.</summary>
    [Fact]
    public void TrimPropertyByNameThrowsForANonStringProperty()
    {
        SampleModel instance = new();

        Assert.Throws<ArgumentException>(() =>
            TrimPropertyObjectExtension.TrimProperty(instance, nameof(SampleModel.Number))
        );
    }

    /// <summary>
    ///     Rejects a get-only string because the trimmed result cannot be assigned.
    /// </summary>
    [Fact]
    public void TrimPropertyByNameThrowsForAReadOnlyProperty()
    {
        SampleModel instance = new();

        Assert.Throws<ArgumentException>(() =>
            TrimPropertyObjectExtension.TrimProperty(instance, nameof(SampleModel.FixedValue))
        );
    }

    /// <summary>
    ///     Supports selecting the property through an expression instead of a name string.
    /// </summary>
    [Fact]
    public void TrimPropertyBySelectorTrimsTheCurrentValue()
    {
        SampleModel instance = new() { Name = "  selector-trimmed  " };

        instance.TrimProperty(m => m.Name);

        Assert.Equal("selector-trimmed", instance.Name);
    }
}
