using System.Net;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Common.Wire.Records;
using Ninlil.Dns.Server.Core.Pipeline;

// Define our namespace.
namespace Ninlil.Dns.Server.Tsig.Tests;

/// <summary>Runs the same TKEY wire exchange with a fake provider and in the standalone KDC process.</summary>
internal static class GssTkeyTestClient
{
    private static readonly DnsName Algorithm = DnsName.Parse("gss-tsig");
    private static readonly TkeyRecordDataCodec Codec = new();

    /// <summary>Builds the key exchange shared by the fake and native Kerberos tests.</summary>
    internal static DnsMessage Tkey(
        DnsName key,
        byte[] token,
        TkeyModeEnum mode = TkeyModeEnum.GssApiNegotiation,
        DnsName algorithm = null
    ) =>
        new()
        {
            Id = 21,
            Questions = [new(key, DnsResourceRecordTypeEnum.TKey, DnsClassEnum.Any)],
            AdditionalRecords =
            [
                new(
                    key,
                    DnsResourceRecordTypeEnum.TKey,
                    DnsClassEnum.Any,
                    0,
                    Codec.Write(
                        new TkeyRecordData(
                            algorithm ?? Algorithm,
                            0,
                            0,
                            mode,
                            DnsResponseCodeEnum.NoError,
                            token,
                            []
                        )
                    )
                ),
            ],
        };

    /// <summary>Exercises the wire pipeline with an optional datagram transport limit.</summary>
    internal static async Task<DnsMessage> SendAsync(
        DnsQueryProcessingPipeline pipeline,
        DnsMessage request,
        DnsTransportProtocolEnum protocol,
        int? limit = null
    )
    {
        TaskCompletionSource<DnsMessage> reply = new(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        await pipeline.EnqueueAsync(
            new DnsInboundMessage(
                DnsMessageWriter.Write(request),
                protocol,
                IPAddress.Loopback,
                (bytes, _) =>
                {
                    reply.TrySetResult(DnsMessageReader.Read(bytes.Span));
                    return ValueTask.CompletedTask;
                }
            )
            {
                MaxResponseOctets = limit,
                OnDropped = reason =>
                    reply.TrySetException(new InvalidOperationException(reason.ToString())),
            },
            default
        );
        return await reply.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }
}
