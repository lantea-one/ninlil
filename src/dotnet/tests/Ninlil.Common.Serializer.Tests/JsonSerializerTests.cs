using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using Ninlil.Common.Serializer;

// Define our namespace.
namespace Ninlil.Common.Serializer.Tests;

/// <summary>
///     These tests cover the <see cref="JsonSerializer" /> static wrapper: round trips, null and
///     malformed input, property names kept as declared (no naming policy), and
///     <see cref="JsonSerializer.GetOptions" />, which must return read-only options unchanged
///     and must not add a converter type that is already present. They change no process-wide state
///     and run in parallel with other classes; the tests that change the shared defaults or the
///     shared converter list are in <see cref="JsonSerializerProcessWideTests" />.
/// </summary>
public class JsonSerializerTests
{
    /// <summary>
    ///     Exposes the subset of members available when serialization uses an interface as its
    ///     declared type.
    /// </summary>
    private interface IHasName
    {
        /// <summary>The name included in the interface serialization contract.</summary>
        string Name { get; }
    }

    /// <summary>
    ///     Adds a property absent from the interface so the tests can distinguish runtime and
    ///     declared types.
    /// </summary>
    private class Concrete : IHasName
    {
        /// <summary>
        ///     Provides the property visible to both declared-type and runtime-type serialization.
        /// </summary>
        public string Name { get; set; }

        /// <summary>
        ///     Marks output that includes the concrete contract.
        /// </summary>
        public int OnlyOnConcrete { get; set; }
    }

    /// <summary>
    ///     Carries text for exercising quoting, formatting, and round trips.
    /// </summary>
    private class Simple
    {
        /// <summary>
        ///     Preserves the exact string across the serializer's read and write paths.
        /// </summary>
        public string Value { get; set; }
    }

    /// <summary>
    ///     Provides a property that requires a registered IP address converter.
    /// </summary>
    private class Addressed
    {
        /// <summary>
        ///     Holds the address checked when the wrapper enriches explicit caller options.
        /// </summary>
        public IPAddress Address { get; set; }
    }

    /// <summary>
    ///     Checks that a text property survives a round trip through the default JSON options.
    /// </summary>
    [Fact]
    public void Serialize_Deserialize_RoundTrips()
    {
        var payload = new Simple { Value = "hello" };

        string json = JsonSerializer.Serialize(payload);
        Simple result = JsonSerializer.Deserialize<Simple>(json);

        Assert.Equal("hello", result.Value);
    }

    /// <summary>
    ///     Preserves the declared PascalCase name in output produced by the static wrapper.
    /// </summary>
    [Fact]
    public void Serialize_UsesPascalCase_NoNamingPolicyApplied()
    {
        // JsonSerializer sets no PropertyNamingPolicy, so property names round-trip as declared
        // (PascalCase).
        string json = JsonSerializer.Serialize(new Simple { Value = "x" });

        Assert.Contains("\"Value\":\"x\"", json);
    }

    /// <summary>
    ///     Recognizes absent and whitespace-only input without trying to parse a JSON document.
    /// </summary>
    [Fact]
    public void Deserialize_NullOrEmptyJson_ReturnsDefault()
    {
        Assert.Null(JsonSerializer.Deserialize<Simple>(null));
        Assert.Null(JsonSerializer.Deserialize<Simple>(""));
        Assert.Null(JsonSerializer.Deserialize<Simple>("   "));
    }

    /// <summary>
    ///     Checks that the Type-based overload also accepts absent and empty input.
    /// </summary>
    [Fact]
    public void Deserialize_NonGeneric_NullOrEmptyJson_ReturnsNull()
    {
        Assert.Null(JsonSerializer.Deserialize(typeof(Simple), null));
        Assert.Null(JsonSerializer.Deserialize(typeof(Simple), ""));
    }

    /// <summary>
    ///     Distinguishes an absent payload from the four-character JSON literal null.
    /// </summary>
    [Fact]
    public void Serialize_NullPayload_ReturnsNull()
    {
        Assert.Null(JsonSerializer.Serialize((object)null));
    }

    /// <summary>
    ///     Distinguishes pretty output from compact output by checking for line breaks.
    /// </summary>
    [Fact]
    public void SerializePretty_ProducesIndentedOutput()
    {
        string compact = JsonSerializer.Serialize(new Simple { Value = "x" });
        string pretty = JsonSerializer.SerializePretty(new Simple { Value = "x" });

        Assert.DoesNotContain("\n", compact);
        Assert.Contains("\n", pretty);
    }

    /// <summary>
    ///     Requires the success flag and the bound property for valid JSON.
    /// </summary>
    [Fact]
    public void TryDeserialize_ValidJson_ReturnsTrue()
    {
        bool success = JsonSerializer.TryDeserialize("""{"Value":"x"}""", out Simple result);

        Assert.True(success);
        Assert.Equal("x", result.Value);
    }

    /// <summary>
    ///     Checks that invalid syntax leaves no result and reports failure without throwing.
    /// </summary>
    [Fact]
    public void TryDeserialize_MalformedJson_ReturnsFalse()
    {
        bool success = JsonSerializer.TryDeserialize("not json", out Simple result);

        Assert.False(success);
        Assert.Null(result);
    }

    /// <summary>
    ///     Checks that the successful try-write path supplies the serialized property as well as
    ///     its flag.
    /// </summary>
    [Fact]
    public void TrySerialize_ValidPayload_ReturnsTrue()
    {
        bool success = JsonSerializer.TrySerialize(new Simple { Value = "x" }, out string json);

        Assert.True(success);
        Assert.Contains("\"Value\":\"x\"", json);
    }

    /// <summary>
    ///     Preserves the identity and converter count of options already frozen by the framework.
    /// </summary>
    [Fact]
    public void GetOptions_ReadOnlyInstance_IsReturnedVerbatim_NotMutated()
    {
        // Make the options read-only by using them for a serialization first.
        var options = new JsonSerializerOptions();
        _ = System.Text.Json.JsonSerializer.Serialize(new Simple(), options);
        Assert.True(options.IsReadOnly);

        int converterCountBefore = options.Converters.Count;

        // Changing read-only options (WriteIndented, converters) would throw
        // InvalidOperationException, so GetOptions must return them untouched.
        JsonSerializerOptions result = JsonSerializer.GetOptions(options);

        Assert.Same(options, result);
        Assert.Equal(converterCountBefore, result.Converters.Count);
    }

    /// <summary>
    ///     Checks that feeding completed options back into the wrapper keeps one entry per
    ///     converter type.
    /// </summary>
    [Fact]
    public void GetOptions_CalledRepeatedly_OnSameMutableInstance_DoesNotDuplicateConverters()
    {
        var options = new JsonSerializerOptions();

        // GetOptions returns a completed copy and leaves the caller's instance alone, so the
        // duplicate check runs on the copy that is handed back again.
        JsonSerializerOptions first = JsonSerializer.GetOptions(options);
        JsonSerializerOptions second = JsonSerializer.GetOptions(first);
        JsonSerializerOptions third = JsonSerializer.GetOptions(second);

        // Each converter TYPE in the library's default set must appear at most once, however
        // often the completed options are passed through GetOptions() again.
        var converterTypeCounts = third
            .Converters.GroupBy(c => c.GetType())
            .ToDictionary(g => g.Key, g => g.Count());

        Assert.All(converterTypeCounts, kvp => Assert.Equal(1, kvp.Value));
    }

    /// <summary>
    ///     Checks that only the returned copy acquires shared converters and the requested
    ///     indentation.
    /// </summary>
    [Fact]
    public void GetOptions_MutableCallerOptions_AreNotChanged_AndACompletedCopyIsReturned()
    {
        var callerOptions = new JsonSerializerOptions { WriteIndented = false };

        JsonSerializerOptions result = JsonSerializer.GetOptions(callerOptions, pretty: true);

        Assert.Empty(callerOptions.Converters);
        Assert.False(callerOptions.WriteIndented);
        Assert.NotSame(callerOptions, result);
        Assert.NotEmpty(result.Converters);
        Assert.True(result.WriteIndented);
    }

    /// <summary>
    ///     Completes plain caller options with IP address support without changing their converter
    ///     list.
    /// </summary>
    [Fact]
    public void Deserialize_WithExplicitOptions_UsesTheSharedConverters()
    {
        // System.Text.Json has no built-in IPAddress converter, so this only works when the
        // shared IpAddressJsonConverter is added to the caller's plain options.
        var plain = new JsonSerializerOptions();

        Addressed result = JsonSerializer.Deserialize<Addressed>(
            """{"Address":"192.0.2.1"}""",
            plain
        );

        Assert.Equal(IPAddress.Parse("192.0.2.1"), result.Address);
        Assert.Empty(plain.Converters);
    }

    /// <summary>
    ///     Checks that writing an IP address leaves the caller's converter list empty and its
    ///     options mutable.
    /// </summary>
    [Fact]
    public void Serialize_WithExplicitOptions_LeavesTheCallersOptionsUnchanged()
    {
        var plain = new JsonSerializerOptions();

        string json = JsonSerializer.Serialize(
            new Addressed { Address = IPAddress.Loopback },
            plain
        );

        Assert.Contains("127.0.0.1", json);
        Assert.Empty(plain.Converters);
        Assert.False(plain.IsReadOnly);
    }

    /// <summary>
    ///     Pins the escaping of persisted compact JSON and checks that reading restores the
    ///     original text.
    /// </summary>
    [Fact]
    public void Serialize_Compact_IsByteIdenticalToTheOptionsOutput_AndKeepsTextExact()
    {
        // Persisted records, journals, backups and broker messages depend on the compact format.
        // A literal expected string detects changes that both serializers would otherwise share.
        var payload = new Simple { Value = "q\" c\": \"d \\ line\nnext \u00e9\u4e2d" };
        const string expected =
            "{\"Value\":\"q\\u0022 c\\u0022: \\u0022d \\\\ line\\nnext \\u00E9\\u4E2D\"}";

        string json = JsonSerializer.Serialize(payload);

        Assert.Equal(expected, json);
        Assert.Equal(
            System.Text.Json.JsonSerializer.Serialize(
                payload,
                typeof(Simple),
                JsonSerializer.GetOptions()
            ),
            json
        );
        Assert.Equal(payload.Value, JsonSerializer.Deserialize<Simple>(json).Value);
    }

    /// <summary>
    ///     Checks that formatted JSON preserves embedded quotes and line breaks when read again.
    /// </summary>
    [Fact]
    public void SerializePretty_Output_DeserializesBackToAnEqualPayload()
    {
        var payload = new Simple { Value = "a \"quoted\": value\nline" };

        string json = JsonSerializer.SerializePretty(payload);

        Assert.Contains("\n", json);
        Assert.Equal(payload.Value, JsonSerializer.Deserialize<Simple>(json).Value);
    }

    /// <summary>
    ///     Checks the defaults for comments, trailing commas, case-insensitive reads, indentation,
    ///     and shared converters.
    /// </summary>
    [Fact]
    public void GetOptions_NoArguments_AppliesLibraryDefaults()
    {
        JsonSerializerOptions options = JsonSerializer.GetOptions();

        Assert.True(options.AllowTrailingCommas);
        Assert.True(options.PropertyNameCaseInsensitive);
        Assert.Equal(JsonCommentHandling.Skip, options.ReadCommentHandling);
        Assert.False(options.WriteIndented);
        Assert.NotEmpty(options.Converters);
    }

    /// <summary>
    ///     Checks that callers can request indentation when obtaining options without a
    ///     caller-supplied instance.
    /// </summary>
    [Fact]
    public void GetOptions_PrettyFlag_SetsWriteIndented()
    {
        JsonSerializerOptions options = JsonSerializer.GetOptions(pretty: true);

        Assert.True(options.WriteIndented);
    }

    /// <summary>
    ///     Checks that the object overload includes runtime-only members of an interface-typed
    ///     payload.
    /// </summary>
    [Fact]
    public void Serialize_WithExplicitConcreteType_SerializesConcreteMembers()
    {
        // The non-generic Serialize(object payload) overload takes the type from
        // payload.GetType() (not the compile-time type), so an interface-typed variable still
        // serializes the concrete shape.
        IHasName asInterface = new Concrete { Name = "n", OnlyOnConcrete = 42 };

        string json = JsonSerializer.Serialize((object)asInterface);

        Assert.Contains("\"OnlyOnConcrete\":42", json);
    }

    /// <summary>
    ///     Checks that the generic overload limits output to members declared on the inferred
    ///     interface.
    /// </summary>
    [Fact]
    public void SerializeGeneric_WithInterfaceTypeArgument_SerializesOnlyInterfaceMembers()
    {
        // The generic Serialize<TSource>(TSource payload) overload passes typeof(TSource), so an
        // interface TSource serializes only the interface's properties. This mirrors
        // System.Text.Json's generic API; the test pins the behavior.
        IHasName asInterface = new Concrete { Name = "n", OnlyOnConcrete = 42 };

        string json = JsonSerializer.Serialize(asInterface);

        Assert.Contains("\"Name\":\"n\"", json);
        Assert.DoesNotContain("OnlyOnConcrete", json);
    }
}
