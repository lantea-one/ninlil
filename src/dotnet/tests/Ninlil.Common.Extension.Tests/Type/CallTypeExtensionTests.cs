using Ninlil.Common.Extension.Tests.TestSupport;
using Ninlil.Common.Extension.Type;

// Define our namespace.
namespace Ninlil.Common.Extension.Tests.Type;

/// <summary>
///     These tests call methods on <c>SampleCallableModel</c> through <see cref="CallTypeExtension" />.
///     Its overloads for 0 to 24 typed arguments all forward to two reflection paths (call on a given
///     instance, or call a static method or a new instance's method from the type), which are tested
///     here. The typed overloads are exercised with 0, 1, 2 and 5 arguments; the others forward the
///     same way.
/// </summary>
public class CallTypeExtensionTests
{
    /// <summary>Dispatches a reflected call against the supplied instance.</summary>
    [Fact]
    public void CallMethodOnInstanceInvokesInstanceMethod()
    {
        SampleCallableModel instance = new();

        object result = typeof(SampleCallableModel).CallMethod(
            instance,
            nameof(instance.InstanceGreet)
        );

        Assert.Equal("instance-hello", result);
    }

    /// <summary>Passes the caller's text argument through to an instance method.</summary>
    [Fact]
    public void CallMethodOnInstanceWithArgumentsPassesThemThrough()
    {
        SampleCallableModel instance = new();

        object result = typeof(SampleCallableModel).CallMethod(
            instance,
            nameof(instance.Echo),
            "hi"
        );

        Assert.Equal("hi", result);
    }

    /// <summary>
    ///     Reports an unresolved member name as a missing-method error even with a valid target
    ///     instance.
    /// </summary>
    [Fact]
    public void CallMethodOnInstanceThrowsForUnknownMethodName()
    {
        SampleCallableModel instance = new();

        Assert.Throws<MissingMethodException>(() =>
            typeof(SampleCallableModel).CallMethod(instance, "DoesNotExist")
        );
    }

    /// <summary>
    ///     Returns the instance method's result as a string through the typed overload.
    /// </summary>
    [Fact]
    public void CallMethodGenericOnInstanceReturnsTypedResult()
    {
        SampleCallableModel instance = new();

        string result = typeof(SampleCallableModel).CallMethod<string>(
            instance,
            nameof(instance.Echo),
            "typed"
        );

        Assert.Equal("typed", result);
    }

    /// <summary>Resolves a static greeting when the caller supplies a type alone.</summary>
    [Fact]
    public void CallMethodOnTypeDispatchesToStaticMethodWithoutInstantiating()
    {
        object result = typeof(SampleCallableModel).CallMethod(
            nameof(SampleCallableModel.StaticGreet)
        );

        Assert.Equal("static-hello", result);
    }

    /// <summary>
    ///     Constructs a target when a type-only call resolves to an instance member.
    /// </summary>
    [Fact]
    public void CallMethodOnTypeDispatchesToInstanceMethodByCreatingAnInstance()
    {
        SampleCallableModel probe = new();

        object result = typeof(SampleCallableModel).CallMethod(nameof(probe.InstanceGreet));

        Assert.Equal("instance-hello", result);
    }

    /// <summary>Requires an exact-case name when resolving a static member.</summary>
    [Fact]
    public void CallMethodOnType_WithAWrongCaseStaticName_ThrowsMissingMethodException()
    {
        Assert.Throws<MissingMethodException>(() =>
            typeof(SampleCallableModel).CallMethod("staticgreet")
        );
    }

    /// <summary>Requires an exact-case name when falling back to instance dispatch.</summary>
    [Fact]
    public void CallMethodOnType_WithAWrongCaseInstanceName_ThrowsMissingMethodException()
    {
        Assert.Throws<MissingMethodException>(() =>
            typeof(SampleCallableModel).CallMethod("instancegreet")
        );
    }

    /// <summary>
    ///     Requires an exact-case name even when the caller supplies generic arguments.
    /// </summary>
    [Fact]
    public void CallMethodOnType_WithAWrongCaseGenericName_ThrowsMissingMethodException()
    {
        Assert.Throws<MissingMethodException>(() =>
            typeof(SampleCallableModel).CallMethod("identity", [typeof(string)], "x")
        );
    }

    /// <summary>
    ///     Reports a missing member when neither type-level dispatch path resolves the name.
    /// </summary>
    [Fact]
    public void CallMethodOnTypeThrowsForUnknownMethodName()
    {
        Assert.Throws<MissingMethodException>(() =>
            typeof(SampleCallableModel).CallMethod("DoesNotExist")
        );
    }

    /// <summary>
    ///     Closes the generic method with the supplied type before passing the value.
    /// </summary>
    [Fact]
    public void CallMethodGenericOnTypeWithGenericArgumentsInvokesGenericMethod()
    {
        SampleCallableModel probe = new();

        object result = typeof(SampleCallableModel).CallMethod(
            nameof(probe.Identity),
            [typeof(string)],
            "generic-value"
        );

        Assert.Equal("generic-value", result);
    }

    /// <summary>
    ///     Passes both typed string arguments in order before returning the concatenated result.
    /// </summary>
    [Fact]
    public void CallMethodTypedWithTwoArgumentsPassesBothThrough()
    {
        SampleCallableModel probe = new();

        string result = typeof(SampleCallableModel).CallMethod<string, string, string>(
            nameof(probe.Concatenate),
            "foo",
            "bar"
        );

        Assert.Equal("foobar", result);
    }

    /// <summary>Preserves argument order through the five-argument typed overload.</summary>
    [Fact]
    public void CallMethodTypedWithFiveArgumentsPassesAllThrough()
    {
        SampleCallableModel probe = new();

        string result = typeof(SampleCallableModel).CallMethod<
            string,
            string,
            string,
            string,
            string,
            string
        >(nameof(probe.JoinFive), "a", "b", "c", "d", "e");

        Assert.Equal("a,b,c,d,e", result);
    }
}
