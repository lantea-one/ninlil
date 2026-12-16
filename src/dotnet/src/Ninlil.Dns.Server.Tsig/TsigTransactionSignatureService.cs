using System.Buffers.Binary;
using System.Security.Authentication;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Server.Core.Resolution;
using Ninlil.Dns.Server.Tsig.Gss;
using Ninlil.Dns.Server.Tsig.Options;

// Define our namespace.
namespace Ninlil.Dns.Server.Tsig;

/// <summary>
///     This class adapts <see cref="ITsigService" /> (RFC 8945) to the pipeline's
///     <see cref="IDnsTransactionSignatureService" />. It is what lets
///     <c>DnsQueryProcessingPipeline</c> verify signed QUERY, NOTIFY and UPDATE requests and sign
///     their replies without Server.Core depending on the key store.
///     <para>
///         Kerberos peers use a named context for verification and reply signing (RFC 3645 §5).
///         The pipeline retains that context across response construction, including truncation.
///     </para>
/// </summary>
/// <param name="tsigService">The TSIG engine that verifies and signs.</param>
/// <param name="keyCache">The shared key lookup cache, used to find the key of a BADTIME reply.</param>
/// <param name="services">Provides the optional GSS acceptor store and its signing settings.</param>
public class TsigTransactionSignatureService(
    ITsigService tsigService,
    TsigKeyLookupCache keyCache,
    IServiceProvider services
) : IDnsTransactionSignatureService
{
    /// <summary>
    ///     This constant contains the octets of a TSIG record outside its names and its MAC and
    ///     Other Data: the owner's type, class, TTL and RDLENGTH (10), Time Signed (6), Fudge (2),
    ///     MAC Size (2), Original ID (2), Error (2) and Other Len (2).
    /// </summary>
    private const int FixedRecordOctets = 26;

    /// <summary>The algorithm name returned in the GSS-mode TKEY response (RFC 3645 §4.1.3).</summary>
    internal static readonly DnsName GssAlgorithmName = DnsName.Parse("gss-tsig.");

    // Reserve room before the native provider signs. Reject an unexpectedly large provider
    // token so a signed UDP message cannot grow beyond the budget announced to the pipeline.
    private const int MaximumKerberosMicLength = 128;
    private readonly GssContextStore contexts = services?.GetService<GssContextStore>();
    private readonly TimeProvider clock =
        services?.GetService<TimeProvider>() ?? TimeProvider.System;
    private readonly IOptionsMonitor<TsigServiceOptions> signingOptions = services?.GetService<
        IOptionsMonitor<TsigServiceOptions>
    >();

    /// <summary>Builds an adapter for callers using only configured HMAC keys.</summary>
    public TsigTransactionSignatureService(ITsigService tsigService, TsigKeyLookupCache keyCache)
        : this(tsigService, keyCache, null) { }

    /// <inheritdoc />
    public async ValueTask<DnsTransactionSignature> VerifyAsync(
        DnsQueryContext context,
        CancellationToken stoppingToken = default
    )
    {
        DnsTsigOptions tsig = context.Request.Tsig;

        if (tsig.AlgorithmName.Equals(GssAlgorithmName))
        {
            stoppingToken.ThrowIfCancellationRequested();
            return VerifyGssRequest(context, tsig);
        }

        TsigVerificationResult result = await tsigService.VerifyAsync(
            context.RawMessage,
            context.TsigRecordStartOffset,
            context.Request,
            stoppingToken
        );

        return new DnsTransactionSignature(
            tsig.KeyName.ToString(),
            result.IsValid,
            result.Error,
            tsig
        );
    }

    /// <inheritdoc />
    public async ValueTask<DnsMessage> SignAsync(
        DnsMessage response,
        DnsTransactionSignature signature,
        CancellationToken stoppingToken = default
    )
    {
        // The reply may be a message the caches share between clients, so it is never changed.
        DnsMessage copy = Copy(response);

        if (signature.RequestTsig.AlgorithmName.Equals(GssAlgorithmName))
        {
            stoppingToken.ThrowIfCancellationRequested();
            if (signature.IsVerified || signature.Error == DnsResponseCodeEnum.BadTime)
                return SignGssResponse(copy, signature);

            return await tsigService.SignErrorResponseAsync(
                copy,
                signature.RequestTsig,
                TsigVerificationResult.Failure(signature.Error),
                stoppingToken
            );
        }

        if (signature.IsVerified)
            return await tsigService.SignResponseAsync(
                copy,
                signature.KeyName,
                copy.Id,
                signature.RequestTsig.Mac,
                stoppingToken
            );

        // Only a BADTIME reply is signed, and it needs the key the sender proved it holds.
        TsigKeyEntity key =
            signature.Error == DnsResponseCodeEnum.BadTime
                ? await keyCache.FindAsync(signature.KeyName, stoppingToken)
                : null;

        return await tsigService.SignErrorResponseAsync(
            copy,
            signature.RequestTsig,
            TsigVerificationResult.Failure(signature.Error, key),
            stoppingToken
        );
    }

    /// <inheritdoc />
    public int GetSignatureLength(DnsTransactionSignature signature)
    {
        // FORMERR replies carry no TSIG record.
        if (!signature.IsVerified && signature.Error == DnsResponseCodeEnum.FormatError)
            return 0;

        DnsTsigOptions tsig = signature.RequestTsig;
        int macOctets = 0;
        int otherOctets = 0;

        // A verified reply and a BADTIME reply are signed (full MAC). BADTIME also carries the
        // server time (6 octets). Other errors have an empty MAC.
        if (signature.IsVerified || signature.Error == DnsResponseCodeEnum.BadTime)
        {
            macOctets = tsig.AlgorithmName.Equals(GssAlgorithmName)
                ? MaximumKerberosMicLength
                : TsigAlgorithm.Find(tsig.AlgorithmName)?.DigestLength ?? 0;
            otherOctets = signature.IsVerified ? 0 : 6;
        }

        return FixedRecordOctets
            + tsig.KeyName.WireLength
            + tsig.AlgorithmName.WireLength
            + macOctets
            + otherOctets;
    }

    private DnsTransactionSignature VerifyGssRequest(DnsQueryContext context, DnsTsigOptions tsig)
    {
        DnsTransactionSignature failure = new(
            tsig.KeyName.ToString(),
            false,
            DnsResponseCodeEnum.BadKey,
            tsig
        );
        // RFC 3645 §5.2 assigns BADKEY to unknown contexts and to invalid or replayed MICs.
        if (contexts is null || tsig.Mac.Length == 0)
            return failure;

        byte[] message = TsigCodec.ExtractSignedMessageBytes(
            context.RawMessage,
            context.TsigRecordStartOffset,
            tsig.OriginalId
        );
        byte[] input = TsigCodec.BuildDigestInput(
            TsigDigestKindEnum.Request,
            message,
            tsig,
            null,
            null
        );
        if (!contexts.TryVerify(tsig.KeyName, input, tsig.Mac, out GssReplyLease lease))
            return failure;

        try
        {
            long now = clock.GetUtcNow().ToUnixTimeSeconds();
            if (Math.Abs(now - (long)tsig.TimeSigned) > tsig.Fudge)
                return failure with { Error = DnsResponseCodeEnum.BadTime, SigningLease = lease };
            return failure with
            {
                IsVerified = true,
                Error = DnsResponseCodeEnum.NoError,
                Principal = lease.Principal,
                SigningLease = lease,
            };
        }
        catch
        {
            lease.Dispose();
            throw;
        }
    }

    private DnsMessage SignGssResponse(DnsMessage response, DnsTransactionSignature signature)
    {
        if (signature.SigningLease is not GssReplyLease lease)
            throw new AuthenticationException("The response has no verified GSS signing context.");

        DnsTsigOptions request = signature.RequestTsig;
        long now = clock.GetUtcNow().ToUnixTimeSeconds();
        ulong timeSigned = (ulong)now;
        byte[] other = [];
        if (signature.Error == DnsResponseCodeEnum.BadTime)
        {
            // RFC 8945 §5.2.3 echoes the client's time and places the server's time in Other Data.
            response.ResponseCode = DnsResponseCodeEnum.NotAuthoritative;
            timeSigned = request.TimeSigned;
            Span<byte> seconds = stackalloc byte[8];
            BinaryPrimitives.WriteInt64BigEndian(seconds, now);
            other = seconds[2..].ToArray();
        }

        ushort fudge =
            signature.Error == DnsResponseCodeEnum.BadTime
                ? request.Fudge
                : signingOptions.CurrentValue.DefaultFudgeSeconds;
        DnsTsigOptions unsigned = new(
            request.KeyName,
            GssAlgorithmName,
            timeSigned,
            fudge,
            [],
            request.OriginalId,
            signature.Error,
            other
        );
        byte[] message = TsigCodec.ApplyOriginalId(
            DnsMessageWriter.Write(response),
            request.OriginalId
        );
        // RFC 3645 §4.1.3 signs the final TKEY reply even to an unsigned request. In that case
        // there is no validated request MAC field (including its length) in the RFC 8945 §4.3.1 input.
        TsigDigestKindEnum kind = request.Mac is null
            ? TsigDigestKindEnum.Request
            : TsigDigestKindEnum.FirstResponse;
        byte[] mic = lease.GetMic(
            TsigCodec.BuildDigestInput(kind, message, unsigned, request.Mac, null)
        );
        if (mic.Length is 0 or > MaximumKerberosMicLength)
            throw new AuthenticationException(
                "The Kerberos provider returned an unsupported MIC size."
            );
        response.Tsig = new(
            request.KeyName,
            GssAlgorithmName,
            timeSigned,
            fudge,
            mic,
            request.OriginalId,
            signature.Error,
            other
        );
        return response;
    }

    /// <summary>
    ///     This method copies a message's header and sections, without any TSIG record. The
    ///     records themselves are shared, which is safe because nothing here changes them.
    /// </summary>
    private static DnsMessage Copy(DnsMessage original) =>
        new()
        {
            Id = original.Id,
            IsResponse = original.IsResponse,
            Opcode = original.Opcode,
            IsAuthoritativeAnswer = original.IsAuthoritativeAnswer,
            IsTruncated = original.IsTruncated,
            RecursionDesired = original.RecursionDesired,
            RecursionAvailable = original.RecursionAvailable,
            AuthenticData = original.AuthenticData,
            CheckingDisabled = original.CheckingDisabled,
            ResponseCode = original.ResponseCode,
            Questions = [.. original.Questions],
            Answers = [.. original.Answers],
            AuthorityRecords = [.. original.AuthorityRecords],
            AdditionalRecords = [.. original.AdditionalRecords],
            Edns = original.Edns,
            Tsig = null,
        };
}
