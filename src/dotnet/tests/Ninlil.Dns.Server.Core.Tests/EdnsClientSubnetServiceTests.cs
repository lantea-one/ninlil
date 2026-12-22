using System.Net;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Server.Core.ClientSubnet;
using Ninlil.Dns.Server.Core.Tests.Fakes;

// Define our namespace.
namespace Ninlil.Dns.Server.Core.Tests;

/// <summary>
///     This class tests <see cref="EdnsClientSubnetService" /> with a fixed options monitor,
///     including its precedence: <see cref="EdnsClientSubnetOptions.OverrideAddress" /> wins,
///     then a client-supplied ECS option (scope 0 only) is used with its prefix capped by the
///     configured length, and only then is one built from the
///     client's source address.
/// </summary>
public class EdnsClientSubnetServiceTests
{
    private static readonly IPAddress DownstreamClient = IPAddress.Parse("203.0.113.55");

    private static EdnsClientSubnetService CreateService(EdnsClientSubnetOptions options) =>
        new(new StaticOptionsMonitor<EdnsClientSubnetOptions>(options));

    private static DnsMessage BuildQuery(DnsEdnsOption clientSubnetOption = null) =>
        new()
        {
            Id = 1,
            Opcode = DnsOpcodeEnum.Query,
            Questions =
            {
                new DnsQuestion(
                    DnsName.Parse("example.com."),
                    DnsResourceRecordTypeEnum.A,
                    DnsClassEnum.Internet
                ),
            },
            Edns = clientSubnetOption is null
                ? null
                : new DnsEdnsOptions(0, 1232, false, [clientSubnetOption]),
        };

    /// <summary>
    ///     Disabling client subnet forwarding leaves the outgoing message without an ECS option.
    /// </summary>
    [Fact]
    public void BuildOutboundOptionReturnsNullWhenDisabled()
    {
        EdnsClientSubnetService service = CreateService(
            new EdnsClientSubnetOptions { Enable = false }
        );

        DnsEdnsOption option = service.BuildOutboundOption(DownstreamClient, BuildQuery());

        Assert.Null(option);
    }

    /// <summary>
    ///     The configured override becomes the masked network advertised upstream.
    /// </summary>
    [Fact]
    public void BuildOutboundOptionUsesTheOverrideAddressWhenConfigured()
    {
        EdnsClientSubnetService service = CreateService(
            new EdnsClientSubnetOptions { Enable = true, OverrideAddress = "198.51.100.9" }
        );

        DnsEdnsOption option = service.BuildOutboundOption(DownstreamClient, BuildQuery());

        Assert.NotNull(option);
        Assert.True(EdnsClientSubnetCodec.TryDecode(option, out EdnsClientSubnetOptionData data));
        // /24 default: the override address's host octet is masked away.
        Assert.Equal(IPAddress.Parse("198.51.100.0"), data.Address);
    }

    /// <summary>
    ///     An incoming ECS option takes precedence over the transport address when no override is
    ///     configured.
    /// </summary>
    [Fact]
    public void BuildOutboundOptionUsesAClientSuppliedOptionOverTheRealAddress()
    {
        EdnsClientSubnetService service = CreateService(
            new EdnsClientSubnetOptions { Enable = true, SourcePrefixLengthIPv4 = 24 }
        );
        DnsEdnsOption clientSupplied = EdnsClientSubnetCodec.Encode(
            IPAddress.Parse("192.0.2.200"),
            16,
            scopePrefixLength: 0
        );

        DnsEdnsOption option = service.BuildOutboundOption(
            DownstreamClient,
            BuildQuery(clientSupplied)
        );

        Assert.NotNull(option);
        Assert.True(EdnsClientSubnetCodec.TryDecode(option, out EdnsClientSubnetOptionData data));
        // The client's /16 is below the configured /24, and not DownstreamClient's address.
        Assert.Equal(16, data.SourcePrefixLength);
        Assert.Equal(IPAddress.Parse("192.0.0.0"), data.Address);
    }

    /// <summary>
    ///     A downstream prefix is shortened when it exceeds the configured limit.
    /// </summary>
    [Theory]
    [InlineData("192.0.2.200", 32, "192.0.2.0", 24)]
    [InlineData("192.0.2.200", 16, "192.0.0.0", 16)]
    [InlineData("2001:db8:1:2ff::1", 128, "2001:db8:1:200::", 56)]
    [InlineData("192.0.2.200", 0, "0.0.0.0", 0)]
    public void BuildOutboundOption_ClientPrefix_IsCappedAtTheConfiguredLength(
        string clientAddress,
        int clientPrefix,
        string expectedAddress,
        int expectedPrefix
    )
    {
        EdnsClientSubnetService service = CreateService(
            new EdnsClientSubnetOptions
            {
                Enable = true,
                SourcePrefixLengthIPv4 = 24,
                SourcePrefixLengthIPv6 = 56,
            }
        );
        DnsEdnsOption clientSupplied = EdnsClientSubnetCodec.Encode(
            IPAddress.Parse(clientAddress),
            (byte)clientPrefix,
            scopePrefixLength: 0
        );

        DnsEdnsOption option = service.BuildOutboundOption(
            DownstreamClient,
            BuildQuery(clientSupplied)
        );

        Assert.True(EdnsClientSubnetCodec.TryDecode(option, out EdnsClientSubnetOptionData data));
        Assert.Equal(expectedPrefix, data.SourcePrefixLength);
        Assert.Equal(IPAddress.Parse(expectedAddress), data.Address);
    }

    /// <summary>
    ///     A client option with nonzero scope is ignored in favor of the masked transport address.
    /// </summary>
    [Fact]
    public void BuildOutboundOption_ClientOptionWithNonZeroScope_IsIgnored()
    {
        EdnsClientSubnetService service = CreateService(
            new EdnsClientSubnetOptions { Enable = true, SourcePrefixLengthIPv4 = 24 }
        );
        DnsEdnsOption clientSupplied = EdnsClientSubnetCodec.Encode(
            IPAddress.Parse("192.0.2.200"),
            24,
            scopePrefixLength: 8
        );

        DnsEdnsOption option = service.BuildOutboundOption(
            DownstreamClient,
            BuildQuery(clientSupplied)
        );

        Assert.True(EdnsClientSubnetCodec.TryDecode(option, out EdnsClientSubnetOptionData data));
        Assert.Equal(24, data.SourcePrefixLength);
        Assert.Equal(IPAddress.Parse("203.0.113.0"), data.Address);
    }

    /// <summary>
    ///     The configured override takes precedence even if the downstream message already carries
    ///     an ECS option.
    /// </summary>
    [Fact]
    public void BuildOutboundOption_OverrideAddress_StillWinsOverAClientOption()
    {
        EdnsClientSubnetService service = CreateService(
            new EdnsClientSubnetOptions { Enable = true, OverrideAddress = "198.51.100.9" }
        );
        DnsEdnsOption clientSupplied = EdnsClientSubnetCodec.Encode(
            IPAddress.Parse("192.0.2.200"),
            16,
            scopePrefixLength: 0
        );

        DnsEdnsOption option = service.BuildOutboundOption(
            DownstreamClient,
            BuildQuery(clientSupplied)
        );

        Assert.True(EdnsClientSubnetCodec.TryDecode(option, out EdnsClientSubnetOptionData data));
        Assert.Equal(IPAddress.Parse("198.51.100.0"), data.Address);
    }

    /// <summary>
    ///     If no supplied subnet or override applies, the service masks the connection address.
    /// </summary>
    [Fact]
    public void BuildOutboundOptionSynthesizesFromTheRealDownstreamAddressAsALastResort()
    {
        EdnsClientSubnetService service = CreateService(
            new EdnsClientSubnetOptions { Enable = true, SourcePrefixLengthIPv4 = 24 }
        );

        DnsEdnsOption option = service.BuildOutboundOption(DownstreamClient, BuildQuery());

        Assert.NotNull(option);
        Assert.True(EdnsClientSubnetCodec.TryDecode(option, out EdnsClientSubnetOptionData data));
        Assert.Equal(24, data.SourcePrefixLength);
        Assert.Equal(IPAddress.Parse("203.0.113.0"), data.Address);
    }

    /// <summary>
    ///     Without a candidate address, the service sends no outbound client subnet option.
    /// </summary>
    [Fact]
    public void BuildOutboundOptionReturnsNullWhenNoDownstreamAddressIsKnownAndNothingElseApplies()
    {
        EdnsClientSubnetService service = CreateService(
            new EdnsClientSubnetOptions { Enable = true }
        );

        DnsEdnsOption option = service.BuildOutboundOption(null, BuildQuery());

        Assert.Null(option);
    }

    /// <summary>
    ///     An absent downstream option reports failure and leaves the decoded value null.
    /// </summary>
    [Fact]
    public void TryExtractFromDownstreamRequestReturnsFalseWhenNoEcsOptionIsPresent()
    {
        EdnsClientSubnetService service = CreateService(
            new EdnsClientSubnetOptions { Enable = true }
        );

        bool found = service.TryExtractFromDownstreamRequest(
            BuildQuery(),
            out EdnsClientSubnetOptionData data
        );

        Assert.False(found);
        Assert.Null(data);
    }

    /// <summary>
    ///     Attaching ECS creates a new request without modifying the original's EDNS state.
    /// </summary>
    [Fact]
    public void AttachToRequestClonesRatherThanMutatingTheOriginal()
    {
        DnsMessage original = BuildQuery();
        DnsEdnsOption option = EdnsClientSubnetCodec.Encode(
            IPAddress.Parse("192.0.2.1"),
            24,
            scopePrefixLength: 0
        );

        DnsMessage attached = EdnsClientSubnetService.AttachToRequest(original, option);

        Assert.Null(original.Edns);
        Assert.NotNull(attached.Edns);
        Assert.Contains(
            attached.Edns.Options,
            o => o.Code == (ushort)EdnsOptionCodeEnum.ClientSubnet
        );
    }

    /// <summary>
    ///     The attached subnet replaces the existing ECS value, leaving a single option.
    /// </summary>
    [Fact]
    public void AttachToRequestReplacesRatherThanDuplicatesAnExistingEcsOption()
    {
        DnsEdnsOption existing = EdnsClientSubnetCodec.Encode(
            IPAddress.Parse("192.0.2.1"),
            24,
            scopePrefixLength: 0
        );
        DnsMessage original = BuildQuery(existing);
        DnsEdnsOption replacement = EdnsClientSubnetCodec.Encode(
            IPAddress.Parse("198.51.100.1"),
            24,
            scopePrefixLength: 0
        );

        DnsMessage attached = EdnsClientSubnetService.AttachToRequest(original, replacement);

        DnsEdnsOption onlyEcsOption = Assert.Single(
            attached.Edns.Options,
            o => o.Code == (ushort)EdnsOptionCodeEnum.ClientSubnet
        );
        Assert.True(
            EdnsClientSubnetCodec.TryDecode(onlyEcsOption, out EdnsClientSubnetOptionData data)
        );
        Assert.Equal(IPAddress.Parse("198.51.100.0"), data.Address);
    }
}
