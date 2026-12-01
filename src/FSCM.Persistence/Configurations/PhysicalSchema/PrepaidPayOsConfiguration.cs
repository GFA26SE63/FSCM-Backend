using FSCM.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FSCM.Persistence.Configurations.PhysicalSchema;

public sealed class PrepaidPayOsCheckoutConfiguration : IEntityTypeConfiguration<PrepaidPayOsCheckout>
{
    public void Configure(EntityTypeBuilder<PrepaidPayOsCheckout> builder)
    {
        builder.ToTable("PREPAID_PAYOS_CHECKOUT");
        builder.HasKey(entity => entity.OrderCode);
        builder.Property(entity => entity.OrderCode).ValueGeneratedNever();
        builder.Property(entity => entity.PaymentLinkId).HasMaxLength(100).IsRequired();
        builder.HasIndex(entity => entity.PaymentLinkId).IsUnique();
        builder.HasOne<Payment>().WithMany().HasForeignKey(entity => entity.PaymentId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class PrepaidPayOsTransferConfiguration : IEntityTypeConfiguration<PrepaidPayOsTransfer>
{
    public void Configure(EntityTypeBuilder<PrepaidPayOsTransfer> builder)
    {
        builder.ToTable("PREPAID_PAYOS_TRANSFER");
        builder.HasKey(entity => entity.Reference);
        builder.Property(entity => entity.Reference).HasMaxLength(74);
        builder.Property(entity => entity.PaymentLinkId).HasMaxLength(100).IsRequired();
        builder.Property(entity => entity.Currency).HasMaxLength(3).IsRequired();
        builder.Property(entity => entity.ExceptionReason).HasMaxLength(40);
        builder.Property(entity => entity.ResolvedAt).IsConcurrencyToken();
        builder.Property(entity => entity.ResolutionNote).HasMaxLength(500);
        builder.Property(entity => entity.EvidenceReference).HasMaxLength(500);
        builder.HasOne<Payment>().WithMany().HasForeignKey(entity => entity.PaymentId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<UserAccount>().WithMany().HasForeignKey(entity => entity.ResolvedByUserId).OnDelete(DeleteBehavior.Restrict);
    }
}
