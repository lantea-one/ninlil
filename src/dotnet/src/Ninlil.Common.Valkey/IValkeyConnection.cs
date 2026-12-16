using StackExchange.Redis;

// Define our namespace.
namespace Ninlil.Common.Valkey;

/// <summary>
///     The shared Valkey connection for Ninlil features. Check <see cref="IsConnected" /> before
///     using Valkey and handle a disconnect during a command so the feature can continue locally.
/// </summary>
public interface IValkeyConnection
{
    /// <summary>Whether the client has a usable connection to a server.</summary>
    bool IsConnected { get; }

    /// <summary>The pub/sub client for prefixed channels.</summary>
    /// <exception cref="InvalidOperationException">The connection is still starting or has stopped.</exception>
    ISubscriber Subscriber { get; }

    /// <summary>The client for the database selected by the connection settings.</summary>
    /// <exception cref="InvalidOperationException">The connection is still starting or has stopped.</exception>
    IDatabase Database { get; }

    /// <summary>Qualifies a key or channel with the configured prefix and a colon.</summary>
    /// <param name="suffix">The key or channel name within the Ninlil namespace.</param>
    string Key(string suffix);

    /// <summary>
    ///     Raised when the client restores a command or subscription connection to a server. This can also signal
    ///     when a server first becomes available after a startup outage.
    /// </summary>
    event EventHandler Reconnected;
}
