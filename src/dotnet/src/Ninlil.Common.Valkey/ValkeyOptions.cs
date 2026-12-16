// Define our namespace.
namespace Ninlil.Common.Valkey;

/// <summary>
///     Configures the optional Valkey connection and the features that can share data between
///     Ninlil instances through that connection.
/// </summary>
public sealed class ValkeyOptions
{
    /// <summary>The configuration section for Valkey settings.</summary>
    public const string SectionName = "Valkey";

    /// <summary>
    ///     The StackExchange.Redis connection string. Leave it empty to run without Valkey.
    /// </summary>
    public string ConnectionString { get; set; } = "";

    /// <summary>
    ///     The namespace for keys and channels. Instances that share data use the same prefix.
    /// </summary>
    public string KeyPrefix { get; set; } = "ninlil";

    /// <summary>Whether to notify other instances when local caches need to expire.</summary>
    public bool EnableCacheInvalidation { get; set; } = true;

    /// <summary>Whether to share SignalR messages through Valkey.</summary>
    public bool EnableSignalRBackplane { get; set; }

    /// <summary>Whether to share DNS and admin sign-in rate limits through Valkey.</summary>
    public bool EnableSharedRateLimit { get; set; }

    /// <summary>Whether to share cached forwarded responses through Valkey.</summary>
    public bool EnableSharedForwardedCache { get; set; }
}
