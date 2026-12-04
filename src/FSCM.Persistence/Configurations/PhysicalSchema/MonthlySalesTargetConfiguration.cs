using FSCM.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FSCM.Persistence.Configurations.PhysicalSchema;

public sealed class MonthlySalesTargetConfiguration : IEntityTypeConfiguration<MonthlySalesTarget>
{
    public void Configure(EntityTypeBuilder<MonthlySalesTarget> builder)
    {
        builder.ToTable("MONTHLY_SALES_TARGET");
        builder.HasKey(target => new { target.Month, target.SalesGroupId, target.SalesUserId });
        builder.Property(target => target.RevenueTarget).HasPrecision(18, 2);
        builder.HasOne<SalesGroup>().WithMany().HasForeignKey(target => target.SalesGroupId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<UserAccount>().WithMany().HasForeignKey(target => target.SalesUserId).OnDelete(DeleteBehavior.Restrict);
    }
}
