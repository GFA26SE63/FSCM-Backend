using FSCM.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FSCM.Persistence.Configurations.PhysicalSchema;

public sealed class ProductionPlanConfiguration : IEntityTypeConfiguration<ProductionPlan>
{
    public void Configure(EntityTypeBuilder<ProductionPlan> builder)
    {
        builder.ToTable("PRODUCTION_PLAN", t => {
            t.HasCheckConstraint("CK_PRODUCTION_PLAN_Period", "\"Period\" IN ('month', 'year')");
            t.HasCheckConstraint("CK_PRODUCTION_PLAN_Status", "\"Status\" IN ('Pending', 'Published', 'Superseded', 'Rejected')");
        });
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Status).IsConcurrencyToken();
        builder.Property(x => x.Reason).HasMaxLength(500);
        builder.Property(x => x.RejectionReason).HasMaxLength(500);
        builder.HasIndex(x => new { x.StartDate, x.Period, x.Revision }).IsUnique();
        builder.HasIndex(x => new { x.StartDate, x.Period, x.Status }).IsUnique()
            .HasFilter("\"Status\" IN ('Pending', 'Published')");
    }
}

public sealed class ProductionPlanLineConfiguration : IEntityTypeConfiguration<ProductionPlanLine>
{
    public void Configure(EntityTypeBuilder<ProductionPlanLine> builder)
    {
        builder.ToTable("PRODUCTION_PLAN_LINE", t => t.HasCheckConstraint("CK_PRODUCTION_PLAN_LINE_Quantities",
            "\"PlannedCartons\" >= 0 AND \"OrderedCartons\" >= 0 AND \"OrderCount\" >= 0 AND \"SuggestedCartons\" >= 0"));
        builder.HasKey(x => new { x.PlanId, x.Month, x.ProductId, x.WarehouseId });
        builder.Property(x => x.SourceOrdersJson).HasColumnType("jsonb");
        builder.Property(x => x.OrderedCartons).HasPrecision(18, 3);
        builder.HasOne<ProductionPlan>().WithMany().HasForeignKey(x => x.PlanId);
    }
}
