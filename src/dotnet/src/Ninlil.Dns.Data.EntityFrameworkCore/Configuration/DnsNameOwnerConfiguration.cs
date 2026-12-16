using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Ninlil.Dns.Data.Abstractions.Entity;

// Define our namespace.
namespace Ninlil.Dns.Data.EntityFrameworkCore.Configuration;

/// <summary>
///     This class maps secure-update name claims and enforces one claim per name within a zone.
/// </summary>
public class DnsNameOwnerConfiguration : IEntityTypeConfiguration<DnsNameOwnerEntity>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<DnsNameOwnerEntity> builder)
    {
        builder.ToTable("NinlilDnsNameOwners");
        builder.HasKey(owner => owner.Id);
        builder.Property(owner => owner.Name).HasMaxLength(255).IsRequired();
        builder.Property(owner => owner.Principal).IsRequired();
        builder
            .Property(owner => owner.CreatedAtUtc)
            .HasConversion(
                value => value.UtcTicks,
                value => new DateTimeOffset(value, TimeSpan.Zero)
            );
        builder.HasIndex(owner => new { owner.ZoneId, owner.Name }).IsUnique();
        builder
            .HasOne<ZoneEntity>()
            .WithMany()
            .HasForeignKey(owner => owner.ZoneId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
