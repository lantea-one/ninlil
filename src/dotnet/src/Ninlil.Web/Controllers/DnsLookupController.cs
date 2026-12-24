using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.Serialization;
using System.Security.Authentication;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Exceptions;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Common.Wire.MasterFile;
using Ninlil.Dns.Identity.Authorization;
using Ninlil.Dns.Server.Core.Forwarding;
using Ninlil.Dns.Server.Forwarding;
using Ninlil.Web.Examples.DnsLookup;
using Ninlil.Web.Models;
using Swashbuckle.AspNetCore.Filters;

// Define our namespace.
namespace Ninlil.Web.Controllers;

/// <summary>
///     Sends an operator's question directly to one selected server. The diagnostic path
///     shares the forwarder transports but never adds an endpoint to the live resolver.
/// </summary>
[ApiController]
[Route("api/dns-lookup")]
public sealed class DnsLookupController(
    IUpstreamForwarderDefinitionParser parser,
    IForwarderHostResolver resolver,
    IDnsLookupClient client
) : ControllerBase
{
    /// <summary>The host bounds active diagnostic exchanges independently of normal DNS traffic.</summary>
    public const string PolicyName = "dns-lookup";

    /// <summary>
    ///     Sends one recursive IN question from the Ninlil host. Requires dnslookup:manage.
    ///     NXDOMAIN and other DNS error replies are successful exchanges. Invalid input returns
    ///     400, capacity exhaustion 429, transport or reply failure 502 and timeout 504.
    /// </summary>
    [HttpPost]
    [RequirePermission("dnslookup:manage")]
    [EnableRateLimiting(PolicyName)]
    [SwaggerRequestExample(typeof(DnsLookupRequest), typeof(DnsLookupRequestExample))]
    [SwaggerResponseExample(StatusCodes.Status200OK, typeof(DnsLookupResultExample))]
    [ProducesResponseType<DnsLookupResult>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status502BadGateway)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status504GatewayTimeout)]
    public async Task<ActionResult<DnsLookupResult>> Lookup(
        DnsLookupRequest request,
        CancellationToken stoppingToken
    )
    {
        DnsName name = ParseName(request.Name);
        if (
            !Enum.IsDefined(request.Type)
            || request.Type
                is DnsResourceRecordTypeEnum.Opt
                    or DnsResourceRecordTypeEnum.TKey
                    or DnsResourceRecordTypeEnum.Tsig
                    or DnsResourceRecordTypeEnum.Ixfr
                    or DnsResourceRecordTypeEnum.Axfr
        )
            throw new ValidationException(
                "Choose a DNS question type. Transfers and protocol metadata are not supported."
            );

        UpstreamForwarderDefinition definition = ParseServer(request);
        DnsMessage query = new()
        {
            RecursionDesired = true,
            Questions = { new DnsQuestion(name, request.Type, DnsClassEnum.Internet) },
        };
        long started = Stopwatch.GetTimestamp();
        using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(
            stoppingToken
        );
        deadline.CancelAfter(TimeSpan.FromSeconds(8));
        try
        {
            if (definition.Address is null)
            {
                string host = definition.DohUri?.IdnHost ?? definition.TlsHostName;
                IPAddress[] addresses = await resolver.ResolveAsync(host, deadline.Token);
                IPAddress address =
                    addresses.FirstOrDefault(IsUnicast)
                    ?? throw new InvalidDataException("No unicast address.");
                definition = definition with { Address = address };
            }
            DnsMessage reply = await client.QueryAsync(
                definition,
                query,
                request.Transport == DnsLookupTransport.Tcp,
                deadline.Token
            );
            deadline.Token.ThrowIfCancellationRequested();
            return Ok(
                new DnsLookupResult(
                    MasterFileText.FormatName(name, null),
                    request.Type,
                    request.Transport,
                    definition.Address.ToString(),
                    definition.Port,
                    Math.Round(Stopwatch.GetElapsedTime(started).TotalMilliseconds, 2),
                    ResponseName(reply.ResponseCode),
                    reply.IsAuthoritativeAnswer,
                    reply.IsTruncated,
                    reply.RecursionAvailable,
                    reply.AuthenticData,
                    Records(reply.Answers),
                    Records(reply.AuthorityRecords),
                    Records(reply.AdditionalRecords)
                )
            );
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
            when (exception
                    is OperationCanceledException
                        or TimeoutException
                        or IOException
                        or SocketException
                        or AuthenticationException
                        or HttpRequestException
                        or FormatException
                        or InvalidDataException
                        or NotSupportedException
                        or CryptographicException
                        or ArgumentException
                        or InvalidOperationException
            )
        {
            stoppingToken.ThrowIfCancellationRequested();
            if (deadline.IsCancellationRequested || exception is TimeoutException)
                return Problem(
                    statusCode: StatusCodes.Status504GatewayTimeout,
                    detail: "The DNS lookup timed out."
                );
            // Network exceptions can include OS diagnostics or the complete upstream URL.
            return Problem(
                statusCode: StatusCodes.Status502BadGateway,
                detail: "The selected server did not return a usable DNS reply. Check the server, port and transport."
            );
        }
    }

    private static DnsName ParseName(string input)
    {
        string value = input?.Trim();
        if (value == ".")
            return DnsName.Root;
        if (
            string.IsNullOrEmpty(value)
            || value.Length > 254
            || value.Any(c =>
                char.IsWhiteSpace(c)
                || char.IsControl(c)
                || c is '/' or '\\' or ':' or '@' or '?' or '#'
            )
        )
            throw new ValidationException("Enter a DNS name or a single dot for the root.");
        try
        {
            if (!value.All(char.IsAscii))
                value = new IdnMapping().GetAscii(value);
        }
        catch (ArgumentException)
        {
            throw new ValidationException("Enter a valid internationalized DNS name.");
        }
        if (!DnsName.TryParse(value, out DnsName name))
            throw new ValidationException("The name or one of its labels is invalid or too long.");
        return name;
    }

    private UpstreamForwarderDefinition ParseServer(DnsLookupRequest request)
    {
        string server = request.Server?.Trim();
        if (
            string.IsNullOrEmpty(server)
            || server.Length > 2048
            || server.Any(c =>
                char.IsControl(c) || char.IsWhiteSpace(c) || c is '\\' or '@' or '#' or '?'
            )
        )
            throw new ValidationException(
                "Enter a DNS server without credentials, whitespace, query or fragment."
            );
        string scheme = request.Transport switch
        {
            DnsLookupTransport.Udp => "udp://",
            DnsLookupTransport.Tcp => "tcp://",
            DnsLookupTransport.Tls => "tls://",
            DnsLookupTransport.Quic => "quic://",
            DnsLookupTransport.Https => "https://",
            DnsLookupTransport.DnsCrypt => "sdns://",
            _ => throw new ValidationException("Select a supported DNS transport."),
        };
        bool hasScheme = server.StartsWith(scheme, StringComparison.OrdinalIgnoreCase);
        if (
            !hasScheme
            && (
                request.Transport is DnsLookupTransport.Https or DnsLookupTransport.DnsCrypt
                || server.Contains("://", StringComparison.Ordinal)
            )
        )
            throw new ValidationException($"This transport expects a {scheme} server.");
        try
        {
            UpstreamForwarderDefinition definition = parser.Parse(
                hasScheme ? server : scheme + server
            );
            if (definition.DohUri is Uri uri)
            {
                if (
                    uri.HostNameType
                        is not (UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6)
                    || uri.Port < 1
                    || uri.UserInfo.Length != 0
                )
                    throw new FormatException();
                if (IPAddress.TryParse(uri.IdnHost, out IPAddress literal))
                    definition = definition with { Address = literal };
            }
            if (definition.Address is not null && !IsUnicast(definition.Address))
                throw new FormatException();
            if (
                definition.Protocol == UpstreamForwarderProtocolEnum.DnsCrypt
                && (
                    string.IsNullOrWhiteSpace(definition.DnsCryptProviderName)
                    || !DnsName.TryParse(definition.DnsCryptProviderName, out _)
                )
            )
                throw new FormatException();
            return definition;
        }
        catch (Exception exception) when (exception is FormatException or ArgumentException)
        {
            throw new ValidationException(
                "Invalid DNS server. Check the host, port, HTTPS URL or DNSCrypt stamp."
            );
        }
    }

    private static bool IsUnicast(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();
        if (address.AddressFamily == AddressFamily.InterNetwork)
            return address.GetAddressBytes()[0] is > 0 and < 224;
        return address.AddressFamily == AddressFamily.InterNetworkV6
            && !address.Equals(IPAddress.IPv6Any)
            && !address.IsIPv6Multicast;
    }

    private static string ResponseName(DnsResponseCodeEnum code) =>
        typeof(DnsResponseCodeEnum)
            .GetField(code.ToString())
            ?.GetCustomAttribute<EnumMemberAttribute>()
            ?.Value
        ?? $"RCODE{(int)code}";

    private static DnsLookupRecord[] Records(List<DnsResourceRecord> records) =>
        [
            .. records.Select(record => new DnsLookupRecord(
                MasterFileText.FormatName(record.Name, null),
                MasterFileText.TypeName(record.Type),
                record.Class switch
                {
                    DnsClassEnum.Internet => "IN",
                    DnsClassEnum.Chaos => "CH",
                    DnsClassEnum.Hesiod => "HS",
                    DnsClassEnum.None => "NONE",
                    DnsClassEnum.Any => "ANY",
                    _ => $"CLASS{(ushort)record.Class}",
                },
                record.TimeToLive,
                MasterFileWriter.FormatData(record)
            )),
        ];
}
