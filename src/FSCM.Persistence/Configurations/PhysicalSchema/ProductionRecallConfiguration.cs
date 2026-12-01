using FSCM.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FSCM.Persistence.Configurations.PhysicalSchema;

public sealed class ProductionRecallConfiguration : IEntityTypeConfiguration<ProductionRecall>
{
    public void Configure(EntityTypeBuilder<ProductionRecall> builder)
    {
        builder.ToTable("PRODUCTION_RECALL");
        builder.HasKey(row => row.Id);
        builder.HasIndex(row => row.ProductionBatchId).IsUnique().HasFilter("\"ClosedAt\" IS NULL");
        builder.Property(row => row.Version).IsConcurrencyToken();
        builder.Property(row => row.Reason).HasMaxLength(500).IsRequired();
        builder.HasOne<FactoryProductionBatch>().WithMany().HasForeignKey(row => row.ProductionBatchId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<UserAccount>().WithMany().HasForeignKey(row => row.OpenedByUserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<UserAccount>().WithMany().HasForeignKey(row => row.ClosedByUserId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class ProductionRecallTargetConfiguration : IEntityTypeConfiguration<ProductionRecallTarget>
{
    public void Configure(EntityTypeBuilder<ProductionRecallTarget> builder)
    {
        builder.ToTable("PRODUCTION_RECALL_TARGET");
        builder.HasKey(row => row.Id);
        builder.HasIndex(row => new { row.CaseId, row.LabelId }).IsUnique();
        builder.HasIndex(row => new { row.CaseId, row.QrCode }).IsUnique().HasFilter("\"LabelId\" IS NULL");
        builder.Property(row => row.RootQrCode).HasMaxLength(120).IsRequired();
        builder.Property(row => row.QrCode).HasMaxLength(120).IsRequired();
        builder.Property(row => row.LabelStatus).HasMaxLength(30).IsRequired();
        builder.Property(row => row.Quantity).HasPrecision(18, 3);
        builder.Property(row => row.Outcome).HasMaxLength(30);
        builder.Property(row => row.OutcomeNote).HasMaxLength(500);
        builder.Property(row => row.EvidenceReference).HasMaxLength(500);
        builder.Property(row => row.DocumentReference).HasMaxLength(120);
        builder.HasOne<ProductionRecall>().WithMany().HasForeignKey(row => row.CaseId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<BatchQrLabel>().WithMany().HasForeignKey(row => row.LabelId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Batch>().WithMany().HasForeignKey(row => row.BatchId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Warehouse>().WithMany().HasForeignKey(row => row.WarehouseId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<SalesOrder>().WithMany().HasForeignKey(row => row.SalesOrderId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<UserAccount>().WithMany().HasForeignKey(row => row.AssignedToUserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<UserAccount>().WithMany().HasForeignKey(row => row.ResolvedByUserId).OnDelete(DeleteBehavior.Restrict);
    }
}
