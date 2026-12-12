using FSCM.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FSCM.Persistence.Configurations.PhysicalSchema;

public sealed class DeliveryPlanConfiguration : IEntityTypeConfiguration<DeliveryPlan>
{
    public void Configure(EntityTypeBuilder<DeliveryPlan> b)
    {
        b.ToTable("DELIVERY_PLAN"); b.HasKey(x => x.Id);
        b.HasIndex(x => x.SalesOrderId).IsUnique();
        b.Property(x => x.Status).HasMaxLength(30);
        b.Property(x => x.Note).HasMaxLength(1000);
        b.Property(x => x.ImpactReason).HasMaxLength(1000);
        b.HasIndex(x => new { x.Status, x.CutoffAt });
        b.Property(x => x.Version).IsConcurrencyToken();
        b.HasOne<SalesOrder>().WithMany().HasForeignKey(x => x.SalesOrderId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<UserAccount>().WithMany().HasForeignKey(x => x.ApprovedByUserId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<UserAccount>().WithMany().HasForeignKey(x => x.ConfirmedByUserId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class DeliveryWaveConfiguration : IEntityTypeConfiguration<DeliveryWave>
{
    public void Configure(EntityTypeBuilder<DeliveryWave> b)
    {
        b.ToTable("DELIVERY_WAVE"); b.HasKey(x => x.Id);
        b.Property(x => x.Status).HasMaxLength(30);
        b.Property(x => x.Version).IsConcurrencyToken();
        b.HasIndex(x => new { x.DeliveryPlanId, x.Sequence }).IsUnique();
        b.HasIndex(x => x.ExecutionOrderId).IsUnique();
        b.HasOne<DeliveryPlan>().WithMany().HasForeignKey(x => x.DeliveryPlanId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne<Warehouse>().WithMany().HasForeignKey(x => x.WarehouseId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<SalesOrder>().WithMany().HasForeignKey(x => x.ExecutionOrderId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class DeliveryWaveLineConfiguration : IEntityTypeConfiguration<DeliveryWaveLine>
{
    public void Configure(EntityTypeBuilder<DeliveryWaveLine> b)
    {
        b.ToTable("DELIVERY_WAVE_LINE"); b.HasKey(x => x.Id);
        b.Property(x => x.Quantity).HasPrecision(18, 2);
        b.Property(x => x.SourceKey).HasMaxLength(100);
        b.Property(x => x.SourceKind).HasMaxLength(30);
        b.HasIndex(x => x.SourceKey);
        b.HasOne<DeliveryWave>().WithMany().HasForeignKey(x => x.DeliveryWaveId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne<Product>().WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
        b.ToTable(t => t.HasCheckConstraint("CK_DELIVERY_WAVE_LINE_Quantity", "\"Quantity\" > 0"));
    }
}
