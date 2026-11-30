using FSCM.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FSCM.Persistence.Configurations.PhysicalSchema;

public sealed class WarehouseReturnReceiptConfiguration : IEntityTypeConfiguration<WarehouseReturnReceipt>
{
    public void Configure(EntityTypeBuilder<WarehouseReturnReceipt> entity)
    {
        entity.ToTable("WAREHOUSE_RETURN_RECEIPT");
        entity.HasKey(row => row.Id);
        entity.HasIndex(row => new { row.SourceKind, row.SourceId }).IsUnique();
        entity.HasIndex(row => new { row.WarehouseId, row.Status });
        entity.Property(row => row.SourceKind).HasMaxLength(30);
        entity.Property(row => row.Code).HasMaxLength(80);
        entity.Property(row => row.Status).HasMaxLength(30);
        entity.Property(row => row.ExpectedQuantity).HasPrecision(18, 3);
        entity.Property(row => row.ReceivedQuantity).HasPrecision(18, 3);
        entity.Property(row => row.DebtOffsetAmount).HasPrecision(18, 2);
        entity.Property(row => row.RefundAmount).HasPrecision(18, 2);
        entity.Property(row => row.CartonsJson).HasColumnType("jsonb");
        entity.Property(row => row.Version).IsConcurrencyToken();
        entity.HasOne<Shipment>().WithMany().HasForeignKey(row => row.ShipmentId).OnDelete(DeleteBehavior.Restrict);
        entity.HasOne<Warehouse>().WithMany().HasForeignKey(row => row.WarehouseId).OnDelete(DeleteBehavior.Restrict);
        entity.HasOne<UserAccount>().WithMany().HasForeignKey(row => row.CreatedByUserId).OnDelete(DeleteBehavior.Restrict);
        entity.HasOne<UserAccount>().WithMany().HasForeignKey(row => row.PostedByUserId).OnDelete(DeleteBehavior.Restrict);
    }
}
