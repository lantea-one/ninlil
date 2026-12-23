using System.ComponentModel;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;

// Define our namespace.
namespace Ninlil.Dns.Server.Nftables;

/// <summary>
///     Adds one key to an existing set using the Linux nf_tables UAPI. Each transaction
///     has a private NETLINK_NETFILTER socket so an error or late ACK cannot be mistaken
///     for the result of a later update. Set lifetime and capacity belong to the operator.
/// </summary>
internal static partial class NftablesNetlink
{
    // linux/netlink.h, linux/netfilter/nfnetlink.h and linux/netfilter/nf_tables.h.
    private const ushort BatchBegin = 0x10;
    private const ushort BatchEnd = 0x11;
    private const ushort NewSetElement = (10 << 8) | 12;
    private const ushort Request = 1;
    private const ushort Acknowledge = 4;
    private const ushort Create = 0x400;
    private const ushort Nested = 0x8000;
    private const int HeaderLength = 20; // nlmsghdr and nfgenmsg
    private const uint AddSequence = 2;

    /// <summary>Waits for a kernel acknowledgement with bounded send and receive times.</summary>
    public static void Add(NftablesTarget target, IPAddress address)
    {
        if (!OperatingSystem.IsLinux() || !Environment.Is64BitProcess)
            return;

        byte[] request = BuildRequest(target, address);
        // AF_NETLINK, SOCK_RAW | SOCK_CLOEXEC, NETLINK_NETFILTER.
        int socket = Open(16, 3 | 0x80000, 12);
        if (socket < 0)
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        try
        {
            // On 64-bit Linux a timeval contains seconds and microseconds as two longs.
            long[] limit = [0, 250_000];
            if (SetOption(socket, 1, 20, limit, 16) < 0 || SetOption(socket, 1, 21, limit, 16) < 0)
                throw new Win32Exception(Marshal.GetLastPInvokeError());

            // An unconnected netlink socket sends to port zero (the kernel).
            if (Send(socket, request, request.Length, 0) != request.Length)
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            byte[] reply = new byte[2048];
            byte[] sender = new byte[12];
            uint size = (uint)sender.Length;
            nint count = ReceiveFrom(socket, reply, reply.Length, 0, sender, ref size);
            if (count < 0)
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            if (size != sender.Length || BitConverter.ToUInt32(sender, 4) != 0)
                throw new IOException("Expected a netlink acknowledgement from the kernel.");
            CheckAcknowledgement(reply.AsSpan(0, (int)count));
        }
        finally
        {
            Close(socket);
        }
    }

    /// <summary>
    ///     Encodes NFNL_MSG_BATCH_BEGIN, NFT_MSG_NEWSETELEM and NFNL_MSG_BATCH_END as
    ///     one datagram. CREATE without EXCL makes repeated answers idempotent.
    /// </summary>
    internal static byte[] BuildRequest(NftablesTarget target, IPAddress address)
    {
        byte family = target.Family switch
        {
            "inet" => 1,
            "ip" => 2,
            "ip6" => 10,
            _ => throw new ArgumentException("Unsupported nftables table family.", nameof(target)),
        };
        byte[] key = address.GetAddressBytes();
        // The two NUL-terminated names precede four nested attribute headers and the key.
        int attributes =
            Aligned(5 + target.Table.Length) + Aligned(5 + target.Set.Length) + 16 + key.Length;
        byte[] data = new byte[3 * HeaderLength + attributes];
        int position = 0;
        Header(BatchBegin, Request, 1, 0, 0);
        Header(NewSetElement, Request | Acknowledge | Create, AddSequence, family, attributes);
        Name(1, target.Table);
        Name(2, target.Set);
        Attribute(Nested | 3, 16 + key.Length); // NFTA_SET_ELEM_LIST_ELEMENTS
        Attribute(Nested | 1, 12 + key.Length); // NFTA_LIST_ELEM
        Attribute(Nested | 1, 8 + key.Length); // NFTA_SET_ELEM_KEY
        Attribute(1, 4 + key.Length); // NFTA_DATA_VALUE
        key.CopyTo(data, position);
        position += key.Length;
        Header(BatchEnd, Request, 3, 0, 0);
        return data;

        static int Aligned(int length) => (length + 3) & ~3;

        void Header(ushort type, ushort flags, uint sequence, byte protocol, int payload)
        {
            BitConverter.TryWriteBytes(data.AsSpan(position), HeaderLength + payload);
            BitConverter.TryWriteBytes(data.AsSpan(position + 4), type);
            BitConverter.TryWriteBytes(data.AsSpan(position + 6), flags);
            BitConverter.TryWriteBytes(data.AsSpan(position + 8), sequence);
            data[position + 16] = protocol;
            // nfgenmsg.res_id uses network byte order, unlike the native netlink header.
            if (type is BatchBegin or BatchEnd)
                data[position + 19] = 10;
            position += HeaderLength;
        }

        void Attribute(ushort type, int length)
        {
            BitConverter.TryWriteBytes(data.AsSpan(position), checked((ushort)length));
            BitConverter.TryWriteBytes(data.AsSpan(position + 2), type);
            position += 4;
        }

        void Name(ushort type, string name)
        {
            Attribute(type, 5 + name.Length);
            Encoding.ASCII.GetBytes(name, data.AsSpan(position));
            position += Aligned(name.Length + 1);
        }
    }

    /// <summary>NLMSG_ERROR carries either zero on success or a negative errno.</summary>
    internal static void CheckAcknowledgement(ReadOnlySpan<byte> reply)
    {
        if (
            reply.Length < 20
            || BitConverter.ToUInt32(reply) < 20
            || BitConverter.ToUInt32(reply) > reply.Length
            || BitConverter.ToUInt16(reply[4..]) != 2
        )
            throw new IOException("Malformed nftables netlink acknowledgement.");

        int error = BitConverter.ToInt32(reply[16..]);
        if (error < 0)
            throw new Win32Exception(-error);
        if (error != 0 || BitConverter.ToUInt32(reply[8..]) != AddSequence)
            throw new IOException("Unexpected nftables netlink acknowledgement.");
    }

    [LibraryImport("libc", EntryPoint = "socket", SetLastError = true)]
    private static partial int Open(int family, int type, int protocol);

    [LibraryImport("libc", EntryPoint = "setsockopt", SetLastError = true)]
    private static partial int SetOption(int socket, int level, int option, long[] value, int size);

    [LibraryImport("libc", EntryPoint = "send", SetLastError = true)]
    private static partial nint Send(int socket, byte[] buffer, nint length, int flags);

    [LibraryImport("libc", EntryPoint = "recvfrom", SetLastError = true)]
    private static partial nint ReceiveFrom(
        int socket,
        byte[] buffer,
        nint length,
        int flags,
        byte[] sender,
        ref uint size
    );

    [LibraryImport("libc", EntryPoint = "close")]
    private static partial int Close(int socket);
}
