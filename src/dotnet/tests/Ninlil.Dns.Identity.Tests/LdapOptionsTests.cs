using Ninlil.Dns.Identity.Options;

// Define our namespace.
namespace Ninlil.Dns.Identity.Tests;

/// <summary>
///     Checks the directory settings shared by the API and the direct configuration binder.
///     No login name can change the structure of the configured bind DN.
/// </summary>
public sealed class LdapOptionsTests
{
    private const string Mapping =
        "12345678-1234-1234-1234-123456789abc|cn=Operators,dc=example,dc=test";

    private static LdapOptions Settings() =>
        new()
        {
            Enable = true,
            Host = "directory.example.test",
            UserDnTemplate = "uid={username},ou=people,dc=example,dc=test",
            GroupMappings = [Mapping],
        };

    /// <summary>Only the complete first attribute value can be supplied at login.</summary>
    [Theory]
    [InlineData("uid=prefix{username},dc=test")]
    [InlineData("cn={username},ou={username},dc=test")]
    [InlineData("uid={username}")]
    [InlineData("uid={username},dc=test\n")]
    public void IsReady_MisplacedPlaceholderOrControlCharacter_RefusesTemplate(string template)
    {
        LdapOptions options = Settings();
        options.UserDnTemplate = template;
        Assert.False(options.IsReady());
    }

    /// <summary>The host supplies both the TCP target and TLS name.</summary>
    [Theory]
    [InlineData("ldaps://example.test", false)]
    [InlineData("example.test:636", false)]
    [InlineData("[::1]", false)]
    [InlineData("::1", true)]
    [InlineData("192.0.2.1", true)]
    [InlineData("directory.example.test", true)]
    [InlineData("", false)]
    public void IsReady_Endpoint_RequiresBareHost(string host, bool valid)
    {
        LdapOptions options = Settings();
        options.Host = host;
        Assert.Equal(valid, options.IsReady());
    }

    /// <summary>Environment and file settings must obey the same mapping limits as edits.</summary>
    [Fact]
    public void IsReady_GroupMappings_RequiresDistinctPairsWithinLimit()
    {
        LdapOptions options = Settings();
        options.GroupMappings = [];
        Assert.False(options.IsReady());
        options.GroupMappings = [Mapping, Mapping.ToUpperInvariant()];
        Assert.False(options.IsReady());
        options.GroupMappings = Enumerable.Range(1, 100).Select(i => Mapping + i).ToArray();
        Assert.True(options.IsReady());
        options.GroupMappings = [.. options.GroupMappings, Mapping];
        Assert.False(options.IsReady());
    }

    /// <summary>Simple login names stay within one attribute even at the maximum length.</summary>
    [Fact]
    public void TryGetUserDn_Substitution_RejectsLongNamesAndDnDelimiters()
    {
        LdapOptions options = Settings();
        string name = "a_@.-" + new string('z', 123);
        Assert.True(options.TryGetUserDn(name, out string dn));
        Assert.Equal($"uid={name},ou=people,dc=example,dc=test", dn);
        foreach (
            string invalid in new[]
            {
                "",
                name + "z",
                "a\n",
                "a,b",
                "a+b",
                "a=b",
                "a\\b",
                "a b",
                "élise",
            }
        )
            Assert.False(options.TryGetUserDn(invalid, out _));
    }
}
