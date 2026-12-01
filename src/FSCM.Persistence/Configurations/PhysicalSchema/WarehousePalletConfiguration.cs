using FSCM.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FSCM.Persistence.Configurations.PhysicalSchema;

public sealed class WarehousePalletConfiguration : IEntityTypeConfiguration<WarehousePallet>
{
    public void Configure(EntityTypeBuilder<WarehousePallet> b)
    {
        b.ToTable("WAREHOUSE_PALLET");
        b.HasKey(p => p.Id);
        b.Property(p => p.Code).HasMaxLength(100).IsRequired();
        b.Property(p => p.Version).IsConcurrencyToken();
        b.HasIndex(p => new { p.WarehouseId, p.Code }).IsUnique();
        b.HasOne<Warehouse>().WithMany().HasForeignKey(p => p.WarehouseId).OnDelete(DeleteBehavior.Restrict);
    }
}
