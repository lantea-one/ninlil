using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Ninlil.Dns.Data.Abstractions.Entity;

// Define our namespace.
namespace Ninlil.Dns.Data.EntityFrameworkCore.Configuration;

/// <summary>
///     This class maps <see cref="LogEntity" /> onto the <c>NinlilDnsLogs</c> table.
/// </summary>
public class LogConfiguration : IEntityTypeConfiguration<LogEntity>
{
    /// <summary>
    ///     This method configures the entity type.
    /// </summary>
    /// <param name="builder">The builder used to configure the entity type.</param>
    public void Configure(EntityTypeBuilder<LogEntity> builder)
    {
        builder.ToTable("NinlilDnsLogs");

        builder.HasKey(log => log.Id);

        builder.Property(log => log.Severity).HasConversion<string>().HasMaxLength(32);

        builder.Property(log => log.Category).HasMaxLength(512);
        builder.Property(log => log.Message).IsRequired();

        // Keep a stable page order when entries from one category share a timestamp.
        builder
            .HasIndex(log => new
            {
                log.Category,
                log.TimestampUtc,
                log.Id,
            })
            .IsDescending(false, true, true);

        // Unscoped searches can still start at the requested instant.
        builder.HasIndex(log => new { log.TimestampUtc, log.Severity });
    }
}
