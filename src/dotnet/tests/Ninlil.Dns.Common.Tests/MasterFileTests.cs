using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Common.Wire.MasterFile;

// Define our namespace.
namespace Ninlil.Dns.Common.Tests;

/// <summary>Checks DNS master-file directives, lexical rules and lossless wire-record round trips.</summary>
public sealed class MasterFileTests
{
    private static readonly DnsName Apex = DnsName.Parse("example.test.");

    /// <summary>Owners follow the active origin, including relative origin changes.</summary>
    [Fact]
    public void Read_WithOriginAndRelativeNames_ProducesAbsoluteOwners()
    {
        var result = MasterFileReader.Read(
            "$ORIGIN example.test.\n@ 60 IN A 192.0.2.1\n$ORIGIN sub\nwww 120 IN A 192.0.2.2"
        );
        Assert.Empty(result.Errors);
        Assert.Equal(
            new[] { Apex, DnsName.Parse("www.sub.example.test.") },
            result.Records.Select(record => record.Name)
        );
        Assert.Equal(Apex, result.Origin);
    }

    /// <summary>A familiar address and an opaque private type must survive export exactly.</summary>
    [Fact]
    public void Write_ThenRead_ReturnsTheSameRecords()
    {
        DnsResourceRecord[] records =
        [
            new(Apex, DnsResourceRecordTypeEnum.A, DnsClassEnum.Internet, 60, [192, 0, 2, 1]),
            new(
                DnsName.Parse("x.example.test."),
                (DnsResourceRecordTypeEnum)65400,
                DnsClassEnum.Internet,
                120,
                [0, 255, 1]
            ),
        ];
        var result = MasterFileReader.Read(MasterFileWriter.Write(Apex, records, 60));
        Assert.Empty(result.Errors);
        Assert.Equal(records, result.Records);
    }

    /// <summary>Physical lines of a multiline SOA form one record. Default TTL wins over an explicit prior value.</summary>
    [Fact]
    public void Read_WithContinuationsAndOmittedOwner_AppliesDirectiveAndTracksLines()
    {
        var result = MasterFileReader.Read(
            """
            $ORIGIN example.test.
            $TTL 1h30m
            @ IN 60 SOA ns hostmaster (
               42 3600 600 ; timers
               86400 300 )
               IN NS ns
            ns A 192.0.2.7
            """
        );
        Assert.Empty(result.Errors);
        Assert.Equal(new[] { 3, 6, 7 }, result.RecordLines);
        Assert.Equal(new uint[] { 60, 5400, 5400 }, result.Records.Select(r => r.TimeToLive));
        Assert.Equal(Apex, result.Records[1].Name);
        Assert.Equal(
            result.Records,
            MasterFileReader.Read(MasterFileWriter.Write(Apex, result.Records, 5400)).Records
        );
    }

    /// <summary>Delimiters inside labels and character-strings remain data after a second parse.</summary>
    [Fact]
    public void Read_WithEscapedTextAndLabels_PreservesOctets()
    {
        var result = MasterFileReader.Read(
            """
            \$a\.\;\032\@\. IN TXT "a;b (c)" "d\032e" f\ g ; note
            """,
            Apex
        );
        Assert.Empty(result.Errors);
        var record = Assert.Single(result.Records);
        Assert.Equal("$a.; @."u8.ToArray(), record.Name.Labels[0]);
        Assert.Equal("\u0007a;b (c)\u0003d e\u0003f g"u8.ToArray(), record.Data);
        var copy = MasterFileReader.Read(MasterFileWriter.Write(Apex, result.Records));
        Assert.Empty(copy.Errors);
        Assert.Equal(record, Assert.Single(copy.Records));
    }

    /// <summary>Generic data can encode a native type, a private type or an empty payload.</summary>
    [Fact]
    public void Read_WithGenericData_UsesDeclaredLengthAndHexOctets()
    {
        var result = MasterFileReader.Read(
            """
            @ IN A \# 4 c000 0201
            @ IN TYPE65400 \# 2 aB cD
            @ IN TYPE65401 \# 0
            """,
            Apex
        );
        Assert.Empty(result.Errors);
        Assert.Equal(new byte[] { 192, 0, 2, 1 }, result.Records[0].Data);
        Assert.Equal(new byte[] { 171, 205 }, result.Records[1].Data);
        Assert.Empty(result.Records[2].Data);
        Assert.Equal(
            result.Records,
            MasterFileReader.Read(MasterFileWriter.Write(Apex, result.Records)).Records
        );
    }

    /// <summary>Diagnostics use one-based physical lines even for a continued record.</summary>
    [Theory]
    [InlineData("$INCLUDE other.zone")]
    [InlineData("@ CH TXT version")]
    [InlineData(@"@ TYPE65001 \# 2 aa")]
    [InlineData(@"@ TYPE65001 \# 1 zz")]
    [InlineData("@ TXT ( \n \"text\"")]
    [InlineData("@ TXT \"open")]
    [InlineData(@"@ TXT \256")]
    [InlineData("  A 192.0.2.1")]
    [InlineData("$TTL 4294967295w")]
    public void Read_WithInvalidInput_ReportsTheStartingLine(string entry)
    {
        var result = MasterFileReader.Read(";comment\n\n" + entry, Apex);
        Assert.Empty(result.Records);
        Assert.Equal(3, Assert.Single(result.Errors).Line);
    }

    /// <summary>Byte and physical-line limits include comments and blank lines.</summary>
    [Fact]
    public void Read_WhenLimitsAreExceeded_ReportsAnError()
    {
        var bytes = MasterFileReader.Read(
            ";" + new string('é', MasterFileReader.MaximumBytes / 2),
            Apex
        );
        Assert.Equal(1, Assert.Single(bytes.Errors).Line);
        var lines = MasterFileReader.Read(
            new string('\n', MasterFileReader.MaximumLines) + ";extra",
            Apex
        );
        Assert.Equal(MasterFileReader.MaximumLines + 1, Assert.Single(lines.Errors).Line);
    }

    /// <summary>Canonical output keeps external names absolute and uses generic notation for lossy text.</summary>
    [Fact]
    public void Write_WithMixedRecords_IsStableAndPreservesBinaryData()
    {
        var input = MasterFileReader.Read(
            """
            z IN NS external.invalid.
            a 300 IN TXT \# 2 01FF
            a IN A 192.0.2.1
            @ IN SOA ns hostmaster 1 2 3 4 5
            """,
            Apex
        );
        Assert.Empty(input.Errors);
        var text = MasterFileWriter.Write(Apex, input.Records, 300);
        Assert.StartsWith("$ORIGIN example.test.\n$TTL 300\n@ IN SOA ns hostmaster ", text);
        Assert.Contains(
            "\na IN A 192.0.2.1\na IN TXT \\# 2 01FF\nz 3600 IN NS external.invalid.\n",
            text
        );
        Assert.Equal(text, MasterFileWriter.Write(Apex, input.Records.Reverse(), 300));
        var copy = MasterFileReader.Read(text);
        Assert.Empty(copy.Errors);
        Assert.Equal(input.Records.Reverse(), copy.Records);
    }

    /// <summary>Diagnostic replies can contain names outside the queried zone and unrecognized data.</summary>
    [Fact]
    public void FormatData_WithoutOrigin_ReturnsAbsoluteNamesOrLosslessHex()
    {
        var alias = MasterFileReader.Read("$ORIGIN example.test.\nwww 30 IN CNAME edge");
        Assert.Equal(
            "edge.example.test.",
            MasterFileWriter.FormatData(Assert.Single(alias.Records))
        );
        Assert.Equal(
            @"\# 2 AAFF",
            MasterFileWriter.FormatData(
                new DnsResourceRecord(
                    Apex,
                    (DnsResourceRecordTypeEnum)65400,
                    DnsClassEnum.Internet,
                    0,
                    [170, 255]
                )
            )
        );
        Assert.Equal(
            @"\# 2 7F00",
            MasterFileWriter.FormatData(
                new DnsResourceRecord(
                    Apex,
                    DnsResourceRecordTypeEnum.A,
                    DnsClassEnum.Internet,
                    0,
                    [127, 0]
                )
            )
        );
    }
}
