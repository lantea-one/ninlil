// Define our namespace.
namespace Ninlil.Dns.Server.Forwarding.Caching;

/// <summary>Stores the encoded upstream response and its original cache timestamps for peer forwarders.</summary>
public interface IForwardedResponseSharedStore
{
    /// <summary>Reads a value from the deployment's cache namespace.</summary>
    Task<byte[]> GetAsync(ForwardedResponseCacheKey key);

    /// <summary>Publishes a cacheable answer with a server-side expiration.</summary>
    Task SetAsync(ForwardedResponseCacheKey key, byte[] value, TimeSpan lifetime);
}
