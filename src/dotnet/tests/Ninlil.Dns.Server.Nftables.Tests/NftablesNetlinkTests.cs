using System.ComponentModel;
using System.Net;

// Define our namespace.
namespace Ninlil.Dns.Server.Nftables.Tests;

/// <summary>Checks the Linux nf_tables datagram and reply parser on every platform.</summary>
public sealed class NftablesNetlinkTests
{
    /// <summary>Native headers surround aligned names and a network-order address key.</summary>
    [Theory]
    [InlineData("inet", 1, "192.0.2.42")]
    [InlineData("ip", 2, "198.51.100.42")]
    [InlineData("ip6", 10, "2001:db8::42")]
    public void BuildRequest_Address_EncodesOneBatchedSetInsertion(
        string family,
        byte protocol,
        string address
    )
    {
        IPAddress ip = IPAddress.Parse(address);
        byte[] key = ip.GetAddressBytes();
        byte[] request = NftablesNetlink.BuildRequest(
            new NftablesTarget(family, "routes", "dns"),
            ip
        );
        Assert.Equal(96 + key.Length, request.Length);
        Assert.Equal(20, BitConverter.ToInt32(request));
        Assert.Equal(0x10, BitConverter.ToUInt16(request, 4));
        Assert.Equal(10, request[19]);
        Assert.Equal(request.Length - 40, BitConverter.ToInt32(request, 20));
        Assert.Equal(0x0a0c, BitConverter.ToUInt16(request, 24));
        Assert.Equal(0x405, BitConverter.ToUInt16(request, 26));
        Assert.Equal(2, BitConverter.ToInt32(request, 28));
        Assert.Equal(protocol, request[36]);
        Assert.Equal(11, BitConverter.ToUInt16(request, 40));
        Assert.Equal("routes\0\0"u8.ToArray(), request[44..52]);
        Assert.Equal(8, BitConverter.ToUInt16(request, 52));
        Assert.Equal("dns\0"u8.ToArray(), request[56..60]);
        Assert.Equal(16 + key.Length, BitConverter.ToUInt16(request, 60));
        Assert.Equal(0x8003, BitConverter.ToUInt16(request, 62));
        Assert.Equal(0x8001, BitConverter.ToUInt16(request, 66));
        Assert.Equal(0x8001, BitConverter.ToUInt16(request, 70));
        Assert.Equal(1, BitConverter.ToUInt16(request, 74));
        Assert.Equal(key, request[76..^20]);
        Assert.Equal(0x11, BitConverter.ToUInt16(request, request.Length - 16));
    }

    /// <summary>Only a successful NLMSG_ERROR for the insertion is an acknowledgement.</summary>
    [Fact]
    public void CheckAcknowledgement_KernelReplies_RejectsErrorsAndUnexpectedMessages()
    {
        byte[] reply = new byte[36];
        BitConverter.TryWriteBytes(reply, reply.Length);
        BitConverter.TryWriteBytes(reply.AsSpan(4), (ushort)2);
        BitConverter.TryWriteBytes(reply.AsSpan(8), 2);
        NftablesNetlink.CheckAcknowledgement(reply);
        Assert.Throws<IOException>(() => NftablesNetlink.CheckAcknowledgement(reply[..16]));
        Assert.Throws<IOException>(() => NftablesNetlink.CheckAcknowledgement(reply[..30]));
        BitConverter.TryWriteBytes(reply.AsSpan(8), 3);
        Assert.Throws<IOException>(() => NftablesNetlink.CheckAcknowledgement(reply));
        BitConverter.TryWriteBytes(reply.AsSpan(8), 2);
        BitConverter.TryWriteBytes(reply.AsSpan(16), -2);
        Assert.Equal(
            2,
            Assert
                .Throws<Win32Exception>(() => NftablesNetlink.CheckAcknowledgement(reply))
                .NativeErrorCode
        );
    }
}
