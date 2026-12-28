using FSCM.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FSCM.Persistence.Configurations.PhysicalSchema;

public sealed class WarehouseReturnSupplementConfiguration : IEntityTypeConfiguration<WarehouseReturnSupplement>
{
    public void Configure(EntityTypeBuilder<WarehouseReturnSupplement> entity)
    {
        entity.ToTable("WAREHOUSE_RETURN_SUPPLEMENT");
        entity.HasKey(row => row.Id);
        entity.HasIndex(row => new { row.OriginalReceiptId, row.Number }).IsUnique();
        entity.HasIndex(row => row.SupplementReceiptId).IsUnique();
        entity.HasOne<WarehouseReturnReceipt>().WithMany().HasForeignKey(row => row.OriginalReceiptId).OnDelete(DeleteBehavior.Restrict);
        entity.HasOne<WarehouseReturnReceipt>().WithMany().HasForeignKey(row => row.SupplementReceiptId).OnDelete(DeleteBehavior.Restrict);
    }
}
