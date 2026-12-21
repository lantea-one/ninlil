using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Ninlil.Dns.Data.Abstractions.Entity;

// Define our namespace.
namespace Ninlil.Dns.Data.EntityFrameworkCore.Configuration;

/// <summary>
///     This class maps <see cref="NotificationDeliveryEntity" /> onto the
///     <c>NinlilDnsNotificationDeliveries</c> table, with the indexes the retry and retention
///     queries of <see cref="Ninlil.Dns.Data.Abstractions.Repository.INotificationDeliveryRepository" />
///     rely on. Like <see cref="DnsQueryLogEntryConfiguration" />, the table can grow large.
/// </summary>
public class NotificationDeliveryConfiguration
    : IEntityTypeConfiguration<NotificationDeliveryEntity>
{
    /// <summary>
    ///     This method configures the entity type.
    /// </summary>
    /// <param name="builder">The builder used to configure the entity type.</param>
    public void Configure(EntityTypeBuilder<NotificationDeliveryEntity> builder)
    {
        builder.ToTable("NinlilDnsNotificationDeliveries");

        builder.HasKey(attempt => attempt.Id);

        // The attempts page of a channel filters on ChannelId and orders by CreatedAtUtc
        // then Id, newest first. The index ends in Id so the engine reads the page straight off
        // the index, without sorting every attempt of the channel.
        // The name is explicit because the default is 66 characters and MySQL allows 64.
        builder
            .HasIndex(attempt => new
            {
                attempt.ChannelId,
                attempt.CreatedAtUtc,
                attempt.Id,
            })
            .HasDatabaseName("IX_NinlilDnsNotificationDeliveries_ChannelId_CreatedAtUtc_Id");

        builder.Property(attempt => attempt.ChannelName).HasMaxLength(255);

        builder.Property(attempt => attempt.ChannelKind).HasConversion<string>().HasMaxLength(32);

        builder.Property(attempt => attempt.EventTypeName).HasMaxLength(128);

        builder.Property(attempt => attempt.Status).HasConversion<string>().HasMaxLength(32);

        builder.Property(attempt => attempt.LastErrorMessage).HasMaxLength(4096);

        // Stored as UTC ticks so the due-for-retry comparison (NextRetryDueUtc), the retention
        // comparison (CompletedAtUtc) and the page order (CreatedAtUtc) work on SQLite; see
        // NinlilDnsContext.
        builder
            .Property(attempt => attempt.CreatedAtUtc)
            .HasConversion(
                value => value.UtcTicks,
                value => new DateTimeOffset(value, TimeSpan.Zero)
            );

        builder
            .Property(attempt => attempt.NextRetryDueUtc)
            .HasConversion(
                value => value.HasValue ? value.Value.UtcTicks : (long?)null,
                value => value.HasValue ? new DateTimeOffset(value.Value, TimeSpan.Zero) : null
            );

        builder
            .Property(attempt => attempt.CompletedAtUtc)
            .HasConversion(
                value => value.HasValue ? value.Value.UtcTicks : (long?)null,
                value => value.HasValue ? new DateTimeOffset(value.Value, TimeSpan.Zero) : null
            );

        // The due-for-retry query filters on Status and compares NextRetryDueUtc, with no
        // ordering, so one composite index serves it.
        builder.HasIndex(attempt => new { attempt.Status, attempt.NextRetryDueUtc });

        // The retention sweep filters terminal rows on this column. It needs its own index
        // because a terminal row's NextRetryDueUtc is null.
        builder.HasIndex(attempt => attempt.CompletedAtUtc);
    }
}
