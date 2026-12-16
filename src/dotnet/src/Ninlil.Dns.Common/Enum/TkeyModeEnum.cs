// Define our namespace.
namespace Ninlil.Dns.Common.Enum;

/// <summary>Identifies the purpose of a TKEY exchange on the wire (RFC 2930 §2.5).</summary>
public enum TkeyModeEnum : ushort
{
    /// <summary>The server assigns the key.</summary>
    ServerAssignment = 1,

    /// <summary>The peers exchange Diffie-Hellman keying material.</summary>
    DiffieHellmanExchange = 2,

    /// <summary>The peers negotiate a GSS-API security context.</summary>
    GssApiNegotiation = 3,

    /// <summary>The resolver assigns the key.</summary>
    ResolverAssignment = 4,

    /// <summary>The peers discard the named key.</summary>
    KeyDeletion = 5,
}
