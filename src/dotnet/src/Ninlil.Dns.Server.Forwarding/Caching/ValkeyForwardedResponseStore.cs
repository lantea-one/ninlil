using System.Security.Cryptography;
using System.Text;
using Ninlil.Common.Valkey;

// Define our namespace.
namespace Ninlil.Dns.Server.Forwarding.Caching;

/// <summary>Stores versioned DNS answers under a digest of the complete forwarding key.</summary>
internal sealed class ValkeyForwardedResponseStore(IValkeyConnection connection)
    : IForwardedResponseSharedStore
{
    /// <inheritdoc />
    public async Task<byte[]> GetAsync(ForwardedResponseCacheKey key)
    {
        if (!connection.IsConnected)
            return null;

        // Read one extra byte to distinguish oversized values without transferring them.
        return (byte[])
            await connection.Database.StringGetRangeAsync(
                SharedKey(key),
                0,
                SharedForwardedAnswer.MaximumLength
            );
    }

    /// <inheritdoc />
    public Task SetAsync(ForwardedResponseCacheKey key, byte[] value, TimeSpan lifetime) =>
        connection.IsConnected
            ? connection.Database.StringSetAsync(SharedKey(key), value, lifetime)
            : Task.CompletedTask;

    private string SharedKey(ForwardedResponseCacheKey key) => connection.Key($"fwd:{Digest(key)}");

    /// <summary>Hashes length-delimited fields so two views cannot collide through field separators.</summary>
    internal static string Digest(ForwardedResponseCacheKey key)
    {
        using MemoryStream stream = new();
        using BinaryWriter writer = new(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write((byte)1);
        writer.Write(key.Name.ToCanonicalLower().ToUncompressedWireBytes());
        writer.Write((ushort)key.Type);
        writer.Write((ushort)key.Class);
        writer.Write(key.DnssecOk);
        writer.Write(key.CheckingDisabled);
        writer.Write(key.RecursionDesired);
        writer.Write(key.HasEdns);
        writer.Write(key.Validated);
        writer.Write(key.UpstreamSet ?? "");
        writer.Write(key.ClientSubnet is not null);
        writer.Write(key.ClientSubnet ?? "");
        writer.Write(key.ValidationPolicy ?? "");
        return Convert.ToHexString(
            SHA256.HashData(stream.GetBuffer().AsSpan(0, (int)stream.Length))
        );
    }
}
