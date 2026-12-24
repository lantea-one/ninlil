using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Exceptions;
using Ninlil.Dns.Data.Abstractions.Entity;

// Define our namespace.
namespace Ninlil.Dns.Server.Authoritative.Journal;

/// <summary>Checks the record and zone states that can represent a client-specific or monitored address.</summary>
public static class RecordAnswerPolicy
{
    /// <summary>Validates a pending record against the zone in which it will be stored.</summary>
    /// <exception cref="ValidationException">The address policy is incompatible with the record or zone.</exception>
    public static void Validate(ZoneEntity zone, RecordEntity record)
    {
        if (!record.HasAnswerPolicy())
            return;

        if (zone.Type != ZoneTypeEnum.Primary || zone.IsDnssecSigned)
            throw new ValidationException("Answer policies require an unsigned primary zone.");
        if (
            record.Type is not (DnsResourceRecordTypeEnum.A or DnsResourceRecordTypeEnum.Aaaa)
            || record.Class != DnsClassEnum.Internet
            || record.ManagedByFeature is not null
            || record.DynamicRefreshedUtc is not null
        )
            throw new ValidationException(
                "Answer policies require a static, operator-managed IN A or AAAA record."
            );
        if (record.FailoverPriority is < 0 or > ushort.MaxValue)
            throw new ValidationException("Failover priority must be between 0 and 65535.");
    }
}
