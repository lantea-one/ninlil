using Ninlil.Common.Configuration;

// Define our namespace.
namespace Ninlil.Common.Configuration.Tests;

/// <summary>
///     Both parent sections bind this certificate shape. The mapper must visit each path
///     independently when it discovers the scalar settings.
/// </summary>
file sealed class FakeNestedOptions
{
    /// <summary>
    ///     The file name setting under each parent’s Certificate section.
    /// </summary>
    public string PfxPath { get; set; } = "";

    /// <summary>
    ///     The reload interval in the same section as the certificate file.
    /// </summary>
    public int ReloadSeconds { get; set; }
}

/// <summary>
///     A configuration root that combines scalar, nested and list settings so the mapper must
///     distinguish their shapes.
/// </summary>
file sealed class FakeParentOptionsA
{
    /// <summary>The section prefix for the scalar and certificate mappings.</summary>
    public const string SectionName = "Fake:ParentA";

    /// <summary>A scalar setting directly under the root.</summary>
    public bool Enable { get; set; }

    /// <summary>Certificate settings shared with the other root through their type.</summary>
    public FakeNestedOptions Certificate { get; set; } = new();

    /// <summary>A collection that the scalar environment variable map must omit.</summary>
    public List<string> KnownProxies { get; set; } = [];
}

/// <summary>
///     A second root that exposes the same certificate type under a different section.
/// </summary>
file sealed class FakeParentOptionsB
{
    /// <summary>The independent path for the second set of certificate settings.</summary>
    public const string SectionName = "Fake:ParentB";

    /// <summary>The nested type that the mapper must visit again under this root.</summary>
    public FakeNestedOptions Certificate { get; set; } = new();
}

/// <summary>
///     An options type that requires the caller to specify the configuration section.
/// </summary>
file sealed class FakeOptionsWithNoSectionNameConstant
{
    /// <summary>The setting whose path must begin with the caller's section override.</summary>
    public string DisplayName { get; set; } = "";
}

/// <summary>
///     A root whose final section segment becomes the prefix of another root's property name.
/// </summary>
file sealed class FakeCollidingOptionsOne
{
    /// <summary>The HTTP port is part of the section path in this shape.</summary>
    public const string SectionName = "Fake:Colliding:HttpPort";

    /// <summary>The leaf that completes the colliding variable name.</summary>
    public int Value { get; set; }
}

/// <summary>
///     A root that folds the HTTP port into the property name to test ambiguous mappings.
/// </summary>
file sealed class FakeCollidingOptionsTwo
{
    /// <summary>The shorter path omits the HTTP port segment.</summary>
    public const string SectionName = "Fake:Colliding";

    /// <summary>A single property that maps to the same variable as the nested value.</summary>
    public int HttpPortValue { get; set; }
}

/// <summary>
///     These tests cover <see cref="OptionsEnvironmentVariableMap.BuildMappings" /> by reflecting
///     over the fake options classes in this file and checking the generated table.
/// </summary>
public sealed class OptionsEnvironmentVariableMapTests
{
    /// <summary>A top-level scalar maps back to its exact configuration path.</summary>
    [Fact]
    public void BuildMappings_MapsAScalarLeafProperty()
    {
        IReadOnlyDictionary<string, string> mappings = OptionsEnvironmentVariableMap.BuildMappings([
            new OptionsEnvironmentVariableRoot(typeof(FakeParentOptionsA)),
        ]);

        Assert.Equal("Fake:ParentA:Enable", mappings["NINLIL_FAKE_PARENT_A_ENABLE"]);
    }

    /// <summary>
    ///     Both certificate leaves retain the parent and property names in their paths.
    /// </summary>
    [Fact]
    public void BuildMappings_RecursesIntoANestedComplexProperty()
    {
        IReadOnlyDictionary<string, string> mappings = OptionsEnvironmentVariableMap.BuildMappings([
            new OptionsEnvironmentVariableRoot(typeof(FakeParentOptionsA)),
        ]);

        Assert.Equal(
            "Fake:ParentA:Certificate:PfxPath",
            mappings["NINLIL_FAKE_PARENT_A_CERTIFICATE_PFX_PATH"]
        );
        Assert.Equal(
            "Fake:ParentA:Certificate:ReloadSeconds",
            mappings["NINLIL_FAKE_PARENT_A_CERTIFICATE_RELOAD_SECONDS"]
        );
    }

    /// <summary>
    ///     Reusing an options type under two roots must produce mappings for both paths.
    /// </summary>
    [Fact]
    public void BuildMappings_ReusesTheSameNestedTypeUnderTwoDifferentParents()
    {
        // TlsCertificateOptions is nested under several parents in the application. The
        // visited-type guard must only block a cycle along one path, not reuse across roots.
        IReadOnlyDictionary<string, string> mappings = OptionsEnvironmentVariableMap.BuildMappings([
            new OptionsEnvironmentVariableRoot(typeof(FakeParentOptionsA)),
            new OptionsEnvironmentVariableRoot(typeof(FakeParentOptionsB)),
        ]);

        Assert.Equal(
            "Fake:ParentA:Certificate:PfxPath",
            mappings["NINLIL_FAKE_PARENT_A_CERTIFICATE_PFX_PATH"]
        );
        Assert.Equal(
            "Fake:ParentB:Certificate:PfxPath",
            mappings["NINLIL_FAKE_PARENT_B_CERTIFICATE_PFX_PATH"]
        );
    }

    /// <summary>A list has no single scalar value for an environment variable to supply.</summary>
    [Fact]
    public void BuildMappings_SkipsAListValuedProperty()
    {
        IReadOnlyDictionary<string, string> mappings = OptionsEnvironmentVariableMap.BuildMappings([
            new OptionsEnvironmentVariableRoot(typeof(FakeParentOptionsA)),
        ]);

        Assert.DoesNotContain("NINLIL_FAKE_PARENT_A_KNOWN_PROXIES", mappings.Keys);
    }

    /// <summary>
    ///     An explicit section supplies the root path for a type without a section constant.
    /// </summary>
    [Fact]
    public void BuildMappings_HonorsAnExplicitSectionNameOverride()
    {
        IReadOnlyDictionary<string, string> mappings = OptionsEnvironmentVariableMap.BuildMappings([
            new OptionsEnvironmentVariableRoot(
                typeof(FakeOptionsWithNoSectionNameConstant),
                "Fake:Overridden"
            ),
        ]);

        Assert.Equal(
            "Fake:Overridden:DisplayName",
            mappings["NINLIL_FAKE_OVERRIDDEN_DISPLAY_NAME"]
        );
    }

    /// <summary>
    ///     Mapping fails when neither the type nor its registration specifies a section.
    /// </summary>
    [Fact]
    public void BuildMappings_ThrowsWithoutASectionNameConstantOrOverride()
    {
        Assert.Throws<InvalidOperationException>(() =>
            OptionsEnvironmentVariableMap.BuildMappings([
                new OptionsEnvironmentVariableRoot(typeof(FakeOptionsWithNoSectionNameConstant)),
            ])
        );
    }

    /// <summary>
    ///     A section boundary and a word boundary can produce the same variable name. The
    ///     mapper must reject the ambiguous mapping.
    /// </summary>
    [Fact]
    public void BuildMappings_ThrowsOnAGenuineNameCollision()
    {
        // "Fake:Colliding:HttpPort:Value" and "Fake:Colliding:HttpPortValue" both generate
        // NINLIL_FAKE_COLLIDING_HTTP_PORT_VALUE.
        Assert.Throws<InvalidOperationException>(() =>
            OptionsEnvironmentVariableMap.BuildMappings([
                new OptionsEnvironmentVariableRoot(typeof(FakeCollidingOptionsOne)),
                new OptionsEnvironmentVariableRoot(typeof(FakeCollidingOptionsTwo)),
            ])
        );
    }
}
