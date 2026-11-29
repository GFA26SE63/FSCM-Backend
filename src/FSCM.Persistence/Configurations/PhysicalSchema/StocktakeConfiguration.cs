using FSCM.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FSCM.Persistence.Configurations.PhysicalSchema;

public sealed class StocktakeConfiguration : IEntityTypeConfiguration<Stocktake>
{
    public void Configure(EntityTypeBuilder<Stocktake> b)
    {
        b.ToTable("STOCKTAKE", t => t.HasCheckConstraint("CK_STOCKTAKE_Status", "\"Status\" IN ('Draft','Submitted','Approved','Rejected','Cancelled')"));
        b.HasKey(x => x.Id);
        b.Property(x => x.Code).HasMaxLength(40);
        b.Property(x => x.RequestHash).HasMaxLength(64);
        b.Property(x => x.Status).HasMaxLength(20);
        b.Property(x => x.Note).HasMaxLength(1000);
        b.Property(x => x.ReviewNote).HasMaxLength(1000);
        b.Property(x => x.Version).IsConcurrencyToken();
        b.HasIndex(x => x.Code).IsUnique();
        b.HasIndex(x => new { x.CreatedByUserId, x.OperationId }).IsUnique();
        b.HasIndex(x => new { x.WarehouseId, x.Status, x.CreatedAt });
        b.HasOne<Warehouse>().WithMany().HasForeignKey(x => x.WarehouseId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<UserAccount>().WithMany().HasForeignKey(x => x.CreatedByUserId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<UserAccount>().WithMany().HasForeignKey(x => x.ReviewedByUserId).OnDelete(DeleteBehavior.Restrict);
        b.HasMany(x => x.Lines).WithOne().HasForeignKey(x => x.StocktakeId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class StocktakeLineConfiguration : IEntityTypeConfiguration<StocktakeLine>
{
    public void Configure(EntityTypeBuilder<StocktakeLine> b)
    {
        b.ToTable("STOCKTAKE_LINE", t => t.HasCheckConstraint("CK_STOCKTAKE_LINE_ActualQuantity",
            "\"ActualQuantity\" IS NULL OR (\"ActualQuantity\" >= 0 AND TRUNC(\"ActualQuantity\") = \"ActualQuantity\")"));
        b.HasKey(x => x.Id);
        b.Property(x => x.BatchCode).HasMaxLength(100);
        b.Property(x => x.Sku).HasMaxLength(100);
        b.Property(x => x.ProductName).HasMaxLength(300);
        b.Property(x => x.Reason).HasMaxLength(1000);
        b.Property(x => x.LockFingerprint).HasMaxLength(64);
        b.Property(x => x.SystemQuantity).HasPrecision(18, 3);
        b.Property(x => x.ReservedQuantity).HasPrecision(18, 3);
        b.Property(x => x.LockedQuantity).HasPrecision(18, 3);
        b.Property(x => x.ActualQuantity).HasPrecision(18, 3);
        b.HasIndex(x => new { x.StocktakeId, x.BatchId }).IsUnique();
        b.HasOne<Batch>().WithMany().HasForeignKey(x => x.BatchId).OnDelete(DeleteBehavior.Restrict);
        b.HasMany(x => x.Labels).WithOne().HasForeignKey(x => x.StocktakeLineId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class StocktakeLabelConfiguration : IEntityTypeConfiguration<StocktakeLabel>
{
    public void Configure(EntityTypeBuilder<StocktakeLabel> b)
    {
        b.ToTable("STOCKTAKE_LABEL");
        b.HasKey(x => x.Id);
        b.Property(x => x.QrCode).HasMaxLength(120);
        b.Property(x => x.Status).HasMaxLength(30);
        b.Property(x => x.Quantity).HasPrecision(18, 3);
        b.HasIndex(x => new { x.StocktakeLineId, x.LabelId }).IsUnique();
        b.HasOne<BatchQrLabel>().WithMany().HasForeignKey(x => x.LabelId).OnDelete(DeleteBehavior.Restrict);
    }
}
