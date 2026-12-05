using FSCM.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FSCM.Persistence.Configurations.PhysicalSchema;

public sealed class PromotionProductConfiguration : IEntityTypeConfiguration<PromotionProduct>
{
    public void Configure(EntityTypeBuilder<PromotionProduct> builder)
    {
        builder.ToTable("PROMOTION_PRODUCT", table => table.HasCheckConstraint(
            "CK_PROMOTION_PRODUCT_Rule",
            """("MinimumQuantity" IS NULL AND "DiscountPercent" IS NULL) OR ("MinimumQuantity" IS NOT NULL AND "DiscountPercent" IS NOT NULL AND "MinimumQuantity" >= 1 AND "MinimumQuantity" = trunc("MinimumQuantity") AND "DiscountPercent" BETWEEN 1 AND 100)"""));
        builder.Property(entity => entity.MinimumQuantity).HasPrecision(18, 3);
        builder.Property(entity => entity.DiscountPercent).HasPrecision(5, 2);
        builder.HasKey(entity => entity.Id);
        builder.Property(entity => entity.Id).HasColumnType("uuid").IsRequired();
        builder.Property(entity => entity.PromotionId).HasColumnType("uuid").IsRequired();
        builder.Property(entity => entity.ProductId).HasColumnType("uuid").IsRequired();
        builder.HasIndex(entity => new { entity.PromotionId, entity.ProductId }).IsUnique();
        builder.HasOne<Promotion>()
            .WithMany()
            .HasForeignKey(entity => entity.PromotionId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Product>()
            .WithMany()
            .HasForeignKey(entity => entity.ProductId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
