using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Server.Core.Events;

// Define our namespace.
namespace Ninlil.Dns.Server.Core.Tests.EventBus;

/// <summary>
///     Exercises the query log's answer preview with raw record data, including malformed
///     and sensitive records that must never prevent delivery of a reply.
/// </summary>
public class DnsAnswerSummaryTests
{
    /// <summary>Each TXT string stays quoted and embedded line breaks stay on one record line.</summary>
    [Fact]
    public void Format_TxtWithControlBytes_EscapesEachString()
    {
        string result = DnsAnswerSummary.Format([
            Record(DnsResourceRecordTypeEnum.Txt, [3, 34, 10, 92, 1, 65]),
        ]);
        Assert.EndsWith(" TXT \"\\\"\\010\\\\\" \"A\"", result);
    }

    /// <summary>Invalid typed data still has a bounded hexadecimal representation.</summary>
    [Theory]
    [InlineData(DnsResourceRecordTypeEnum.A)]
    [InlineData(DnsResourceRecordTypeEnum.Cname)]
    [InlineData(DnsResourceRecordTypeEnum.Txt)]
    public void Format_MalformedData_UsesGenericPresentation(DnsResourceRecordTypeEnum type)
    {
        Assert.EndsWith(@" \# 2 C000", DnsAnswerSummary.Format([Record(type, [0xc0, 0])]));
    }

    /// <summary>A single large unknown record is subject to the same cap as a long answer.</summary>
    [Fact]
    public void Format_MaximumOpaqueRecord_LimitsHexOutput()
    {
        string result = DnsAnswerSummary.Format([
            Record((DnsResourceRecordTypeEnum)65000, new byte[ushort.MaxValue]),
        ]);
        Assert.Contains(@" IN TYPE65000 \# 65535 00", result);
        Assert.Equal(512, result.Length);
    }

    /// <summary>Only ordinary records in a mixed answer reach the event bus.</summary>
    [Fact]
    public void Format_AuthenticationRecords_ExcludesTokens()
    {
        DnsResourceRecord key = Record(DnsResourceRecordTypeEnum.TKey, [1, 2]);
        DnsResourceRecord signature = Record(DnsResourceRecordTypeEnum.Tsig, [3, 4]);
        DnsResourceRecord address = Record(DnsResourceRecordTypeEnum.A, [192, 0, 2, 1]);
        Assert.Null(DnsAnswerSummary.Format([key, signature]));
        Assert.Equal(
            DnsAnswerSummary.Format([address]),
            DnsAnswerSummary.Format([key, address, signature])
        );
    }

    private static DnsResourceRecord Record(DnsResourceRecordTypeEnum type, byte[] data) =>
        new(DnsName.Parse("example.test."), type, DnsClassEnum.Internet, 60, data);
}
