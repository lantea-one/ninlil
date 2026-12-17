using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Server.Authoritative.Cache;
using Ninlil.Dns.Server.Authoritative.CloudSync;
using Ninlil.Dns.Server.Authoritative.Journal;
using Ninlil.Dns.Server.Core.Resolution;

// Define our namespace.
namespace Ninlil.Dns.Server.Authoritative.Update;

/// <summary>
///     This class is the <see cref="IDnsQueryResolver" /> for RFC 2136 dynamic update (the
///     UPDATE opcode). It answers FORMERR unless the Zone Section is one SOA/IN question, NOTAUTH
///     when this server does not host that zone or the name is not its apex, and REFUSED unless
///     the zone and sender permit the update. The primary data and ownership checks run
///     together under the write lock in <see cref="IZoneUpdateService.ApplyDynamicUpdateAsync" />.
///     <para>
///         A CloudPrimary zone keeps its local records as the source of truth. An accepted update
///         is applied locally exactly as for a Primary zone and answered NOERROR at once; the
///         resolver then asks <see cref="ICloudZoneSyncTrigger.RequestSync" /> to push the zone, so
///         the answer never waits for the provider (a provider call can take seconds and the
///         client would retransmit). A failed push is reported by the sync service (a warning and
///         <c>CloudDnsZoneSyncFailedEvent</c>) and the next push sends the complete local state.
///         An update that adds a record the providers cannot hold is refused as a whole
///         (<see cref="CloudZoneUpdatePolicy.IsPushable" />). The provider's own SOA serial is
///         unrelated to the local one, because the SOA is never pushed. Without an
///         <see cref="ICloudZoneSyncTrigger" /> the zone waits for its sync interval.
///     </para>
///     <para>
///         Replies are plain messages. The pipeline signs them as its last step
///         (<see cref="IDnsTransactionSignatureService" />), and a request whose signature fails
///         never reaches this class: the pipeline answers it with the RFC 8945 §5.3.2 error reply.
///     </para>
/// </summary>
/// <param name="zoneCache">The cache used to find the zone an update names.</param>
/// <param name="scopeFactory">
///     The factory used to create a scope for the repositories and
///     <see cref="IZoneUpdateService" />.
/// </param>
/// <param name="cloudSync">
///     The trigger used to request a push after a CloudPrimary update, or <see langword="null" />
///     when the zone should wait for its regular sync.
/// </param>
/// <param name="logger">The logger for failed transactions and applied cloud zone updates.</param>
public class DynamicUpdateQueryResolver(
    AuthoritativeZoneCache zoneCache,
    IServiceScopeFactory scopeFactory,
    ICloudZoneSyncTrigger cloudSync = null,
    ILogger<DynamicUpdateQueryResolver> logger = null
) : IDnsQueryResolver
{
    /// <inheritdoc />
    public async ValueTask<DnsQueryResolution> TryResolveAsync(
        DnsQueryContext context,
        CancellationToken stoppingToken = default
    )
    {
        DnsMessage request = context.Request;

        if (request.Opcode != DnsOpcodeEnum.Update)
            return DnsQueryResolution.NotHandled;

        // RFC 2136 §3.1.1: the Zone Section holds exactly one entry.
        if (request.Questions.Count != 1)
            return DnsQueryResolution.Handled(
                ErrorResponse(request, DnsResponseCodeEnum.FormatError)
            );

        // RFC 2136 §3.1.1: the Zone Section's type must be SOA, else FORMERR. That check comes
        // first, as in the RFC.
        DnsQuestion zoneSection = request.Questions[0];

        if (zoneSection.Type != DnsResourceRecordTypeEnum.Soa)
            return DnsQueryResolution.Handled(
                ErrorResponse(request, DnsResponseCodeEnum.FormatError)
            );

        // RFC 2136 §3.1.1: ZCLASS is the class of the zone, and "the ZNAME and ZCLASS are checked
        // to see if the zone so named is one of this server's authority zones, else signal
        // NOTAUTH". This server hosts class IN only, so any other class names no zone here.
        if (zoneSection.Class != DnsClassEnum.Internet)
            return DnsQueryResolution.Handled(
                ErrorResponse(request, DnsResponseCodeEnum.NotAuthoritative)
            );

        CachedZone zone = zoneCache.FindZone(zoneSection.Name);

        // RFC 2136 §3.1.1: a server that does not host the named zone, or is given a name that is
        // not the zone's apex, answers NOTAUTH.
        if (zone is null || zone.ApexName != zoneSection.Name)
            return DnsQueryResolution.Handled(
                ErrorResponse(request, DnsResponseCodeEnum.NotAuthoritative)
            );

        // Reject ineligible senders before taking the writer lock. The service rechecks
        // permission on the primary because revocation can precede a cache refresh.
        if (DynamicUpdatePermission.Authorize(zone.Zone, context) is null)
            return DnsQueryResolution.Handled(ErrorResponse(request, DnsResponseCodeEnum.Refused));

        DynamicUpdateResult result;
        try
        {
            await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
            IZoneUpdateService service =
                scope.ServiceProvider.GetRequiredService<IZoneUpdateService>();
            result = await service.ApplyDynamicUpdateAsync(zone.Zone.Id, context, stoppingToken);
        }
        catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
        {
            // A conflicting database writer invalidates both the prerequisite check and the
            // proposed ownership changes. The client can retry against the new zone contents.
            logger?.LogWarning(
                exception,
                "Could not commit a dynamic update to zone '{ZoneName}'.",
                zone.Zone.Name
            );
            return DnsQueryResolution.Handled(
                ErrorResponse(request, DnsResponseCodeEnum.ServerFailure)
            );
        }

        if (result.RequestCloudSync)
        {
            logger?.LogInformation(
                "Applied a dynamic update to cloud zone '{ZoneName}' ({Added} added, {Removed} removed). A push to the provider is requested.",
                zone.Zone.Name,
                result.Added,
                result.Removed
            );
            cloudSync?.RequestSync(zone.Zone.Id);
        }
        if (result.Code != DnsResponseCodeEnum.NoError)
            return DnsQueryResolution.Handled(ErrorResponse(request, result.Code));

        context.Outcome.SetSource(DnsAnswerSourceEnum.Authoritative);
        return DnsQueryResolution.Handled(SuccessResponse(request, zoneSection));
    }

    /// <summary>
    ///     This method builds the reply to an applied (or empty but valid) update.
    /// </summary>
    private static DnsMessage SuccessResponse(DnsMessage request, DnsQuestion zoneSection) =>
        new()
        {
            Id = request.Id,
            IsResponse = true,
            Opcode = request.Opcode,
            ResponseCode = DnsResponseCodeEnum.NoError,
            Questions = { zoneSection },
        };

    /// <summary>
    ///     This method builds the reply to a rejected update, echoing the question. The response
    ///     code is a plain RCODE; TSIG errors never reach this method, because the pipeline
    ///     answers them. The pipeline signs the reply.
    /// </summary>
    private static DnsMessage ErrorResponse(DnsMessage request, DnsResponseCodeEnum responseCode) =>
        new()
        {
            Id = request.Id,
            IsResponse = true,
            Opcode = request.Opcode,
            ResponseCode = responseCode,
            Questions = [.. request.Questions],
        };
}
