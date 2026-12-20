using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Ninlil.Dns.Data.Abstractions.Entity;

// Define our namespace.
namespace Ninlil.Dns.Data.EntityFrameworkCore.Configuration;

/// <summary>Maps hourly DNS top-list counts and the time-range indexes the dashboard reads.</summary>
public sealed class DnsQueryTopItemConfiguration : IEntityTypeConfiguration<DnsQueryTopItemEntity>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<DnsQueryTopItemEntity> builder)
    {
        builder.ToTable("NinlilDnsQueryTopItems");
        builder.HasKey(item => item.Id);
        builder.Property(item => item.Key).HasMaxLength(255).IsRequired();
        builder.Property(item => item.Kind).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder
            .Property(item => item.BucketStartUtc)
            .HasConversion(
                value => value.UtcTicks,
                value => new DateTimeOffset(value, TimeSpan.Zero)
            );

        builder
            .HasIndex(item => new
            {
                item.NodeId,
                item.BucketStartUtc,
                item.Kind,
                item.Key,
            })
            .IsUnique();
        builder.HasIndex(item => new { item.Kind, item.BucketStartUtc });
        builder.HasIndex(item => item.BucketStartUtc);
    }
}
