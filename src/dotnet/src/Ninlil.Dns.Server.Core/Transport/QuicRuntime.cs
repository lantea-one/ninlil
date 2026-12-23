// Define our namespace.
namespace Ninlil.Dns.Server.Core.Transport;

/// <summary>
///     Guards the listener, forwarders and zone transfers when the host cannot safely initialize
///     the native QUIC runtime. Even a support probe can load the library.
/// </summary>
public static class QuicRuntime
{
    /// <summary>Whether all QUIC entry points must avoid even probing the platform.</summary>
    public static bool IsBlocked { get; private set; }

    /// <summary>Blocks QUIC for this process before any services start.</summary>
    public static void Block() => IsBlocked = true;
}
