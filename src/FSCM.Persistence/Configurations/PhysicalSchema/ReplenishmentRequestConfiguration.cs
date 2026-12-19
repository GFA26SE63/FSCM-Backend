using FSCM.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FSCM.Persistence.Configurations.PhysicalSchema;

public sealed class ReplenishmentRequestConfiguration : IEntityTypeConfiguration<ReplenishmentRequest>
{
    public void Configure(EntityTypeBuilder<ReplenishmentRequest> builder)
    {
        builder.ToTable("REPLENISHMENT_REQUEST", table => table.HasCheckConstraint("CK_REPLENISHMENT_REQUEST_Quantity", "\"Quantity\" > 0"));
        builder.HasKey(row => row.Id);
        builder.HasIndex(row => row.Code).IsUnique();
        // Một ca giao bù chỉ có tối đa một yêu cầu đang mở: chặn tạo trùng kể cả khi gọi đồng thời.
        builder.HasIndex(row => row.ReplacementCaseId).IsUnique()
            .HasFilter("\"Status\" NOT IN ('Rejected', 'Cancelled')");
        builder.Property(row => row.Code).HasMaxLength(40).IsRequired();
        builder.Property(row => row.Status).HasMaxLength(20).IsRequired();
        builder.Property(row => row.Source).HasMaxLength(10).HasDefaultValue("Claim").IsRequired();
        builder.Property(row => row.Reason).HasMaxLength(100);
        builder.Property(row => row.Quantity).HasPrecision(18, 3);
        builder.Property(row => row.Note).HasMaxLength(500);
        builder.Property(row => row.ReviewNote).HasMaxLength(500);
        builder.Property(row => row.FactoryBatchCode).HasMaxLength(80);
        builder.Property(row => row.Version).IsConcurrencyToken();
        builder.HasOne<ReplacementCase>().WithMany().HasForeignKey(row => row.ReplacementCaseId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Warehouse>().WithMany().HasForeignKey(row => row.WarehouseId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Product>().WithMany().HasForeignKey(row => row.ProductId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<UserAccount>().WithMany().HasForeignKey(row => row.RequestedByUserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<UserAccount>().WithMany().HasForeignKey(row => row.ReviewedByUserId).OnDelete(DeleteBehavior.Restrict);
    }
}
