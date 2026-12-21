using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.EntityFrameworkCore.Conversion;

// Define our namespace.
namespace Ninlil.Dns.Data.EntityFrameworkCore.Configuration;

/// <summary>
///     This class maps <see cref="NotificationChannelEntity" /> onto the
///     <c>NinlilDnsNotificationChannels</c> table.
/// </summary>
public class NotificationChannelConfiguration : IEntityTypeConfiguration<NotificationChannelEntity>
{
    /// <summary>
    ///     This method configures the entity type.
    /// </summary>
    /// <param name="builder">The builder used to configure the entity type.</param>
    public void Configure(EntityTypeBuilder<NotificationChannelEntity> builder)
    {
        builder.ToTable("NinlilDnsNotificationChannels");

        builder.HasKey(channel => channel.Id);

        // Subscription names are unique.
        builder.Property(channel => channel.Name).HasMaxLength(255).IsRequired();
        builder.HasIndex(channel => channel.Name).IsUnique();

        builder.Property(channel => channel.Kind).HasConversion<string>().HasMaxLength(32);
        builder.HasIndex(channel => new { channel.Kind, channel.Name });

        builder.Property(channel => channel.TargetUrl).HasMaxLength(2048);

        builder
            .Property(channel => channel.EmailRecipients)
            .HasConversion(new JsonStringListValueConverter(), new JsonStringListValueComparer());

        builder
            .Property(channel => channel.EventTypeNames)
            .HasConversion(new JsonStringListValueConverter(), new JsonStringListValueComparer());

        builder.Property(channel => channel.AuthMode).HasConversion<string>().HasMaxLength(32);

        builder.Property(channel => channel.Comments).HasMaxLength(4096);
    }
}
