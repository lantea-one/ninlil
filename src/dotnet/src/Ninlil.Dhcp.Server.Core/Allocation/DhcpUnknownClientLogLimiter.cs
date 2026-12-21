// Define our namespace.
namespace Ninlil.Dhcp.Server.Core.Allocation;

/// <summary>Limits repeated debug messages from unknown identities across allocation scopes and bounds memory use.</summary>
internal sealed class DhcpUnknownClientLogLimiter(TimeProvider time = null)
{
    private readonly TimeProvider clock = time ?? TimeProvider.System;
    private readonly HashSet<string> logged = new(StringComparer.Ordinal);
    private readonly Queue<(string Identifier, long Timestamp)> recent = new();

    private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    /// <summary>Records the first refusal of an identifier within a minute, up to 4096 distinct identifiers.</summary>
    public bool ShouldLog(string identifier)
    {
        lock (logged)
        {
            long now = clock.GetTimestamp();
            while (
                recent.TryPeek(out var first)
                && clock.GetElapsedTime(first.Timestamp, now) >= Window
            )
                logged.Remove(recent.Dequeue().Identifier);
            if (logged.Count >= 4096 || !logged.Add(identifier))
                return false;
            recent.Enqueue((identifier, now));
            return true;
        }
    }
}
