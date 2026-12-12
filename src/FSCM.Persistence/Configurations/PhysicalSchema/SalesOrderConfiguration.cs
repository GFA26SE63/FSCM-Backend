using FSCM.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using FSCM.Persistence.Configurations;

namespace FSCM.Persistence.Configurations.PhysicalSchema;

public sealed class SalesOrderConfiguration : IEntityTypeConfiguration<SalesOrder>
{
    public void Configure(EntityTypeBuilder<SalesOrder> builder)
    {
        builder.ToTable("SALES_ORDER");
        builder.HasKey(entity => entity.Id);
        builder.Property(x => x.IsDemandOrder).HasDefaultValue(false);
        builder.HasOne<SalesOrder>().WithMany().HasForeignKey(x => x.ParentSalesOrderId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => x.DeliveryWaveId).IsUnique();
        builder.HasOne<Warehouse>().WithMany().HasForeignKey(x => x.FulfillmentWarehouseId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<UserAccount>().WithMany().HasForeignKey(entity => entity.ResponsibleSalesUserIdAtOrder)
            .OnDelete(DeleteBehavior.Restrict);
        builder.Property(entity => entity.Id).HasColumnType("uuid").IsRequired();
        builder.Property(entity => entity.OrderCode).HasMaxLength(40).IsRequired();
        builder.Property(entity => entity.RetailerId).HasColumnType("uuid").IsRequired();
        builder.Property(entity => entity.RetailerCodeSnapshot).HasMaxLength(40).IsRequired();
        builder.Property(entity => entity.RetailerNameSnapshot).HasMaxLength(200).IsRequired();
        builder.Property(entity => entity.SalesGroupId).HasColumnType("uuid").IsRequired();
        builder.Property(entity => entity.CreatedByUserId).HasColumnType("uuid").IsRequired();
        builder.Property(entity => entity.ReviewedByUserId).HasColumnType("uuid").IsRequired(false);
        builder.Property(entity => entity.ClientOrderKey).HasColumnType("uuid").IsRequired();
        builder.Property(entity => entity.RequestHash).HasMaxLength(64).IsRequired();
        builder.Property(entity => entity.Source).HasMaxLength(30).IsRequired();
        builder.Property(entity => entity.Status).HasConversion(new EnumCodeConverter("SalesOrderStatus")).HasColumnType("smallint").IsRequired();
        builder.Property(entity => entity.PaymentMethod).HasConversion(new NullableEnumCodeConverter("PaymentMethod")).HasColumnType("smallint").IsRequired(false);
        builder.Property(entity => entity.DeliveryAddress).HasColumnType("text").IsRequired();
        builder.Property(entity => entity.RequestedDeliveryDate).HasColumnType("date").IsRequired(false);
        builder.Property(entity => entity.Note).HasColumnType("text").IsRequired(false);
        builder.Property(entity => entity.CreditTermDays).IsRequired();
        builder.Property(entity => entity.SubtotalAmount).HasPrecision(18, 2).IsRequired();
        builder.Property(entity => entity.DiscountAmount).HasPrecision(18, 2).IsRequired();
        builder.Property(entity => entity.FinalAmount).HasPrecision(18, 2).IsRequired();
        builder.Property(entity => entity.FinalPricePendingAllocation).IsRequired();
        builder.Property(entity => entity.OfflineEstimatedAmount).HasPrecision(18, 2).IsRequired(false);
        builder.Property(entity => entity.HasOfflineDifference).IsRequired();
        builder.Property(entity => entity.ServerReceivedAt).HasColumnType("timestamp with time zone").IsRequired();
        builder.Property(entity => entity.AcceptedAt).HasColumnType("timestamp with time zone").IsRequired();
        builder.Property(entity => entity.ReviewedAt).HasColumnType("timestamp with time zone").IsRequired(false);
        builder.Property(entity => entity.RejectionReason).HasColumnType("text").IsRequired(false);
        builder.Property(entity => entity.Version).IsRequired().IsConcurrencyToken();
        builder.Property(entity => entity.CreatedAt).HasColumnType("timestamp with time zone").IsRequired();
        builder.Property(entity => entity.UpdatedAt).HasColumnType("timestamp with time zone").IsRequired();
        builder.HasIndex(entity => entity.OrderCode).IsUnique();
        builder.HasIndex(entity => entity.ClientOrderKey).IsUnique();
        builder.HasIndex(entity => new { entity.CreatedByUserId, entity.ServerReceivedAt });
        builder.ToTable(table =>
        {
            table.HasCheckConstraint("CK_SALES_ORDER_Status", "\"Status\" BETWEEN 0 AND 16");
            table.HasCheckConstraint("CK_SALES_ORDER_PaymentMethod", "\"PaymentMethod\" IS NULL OR \"PaymentMethod\" BETWEEN 0 AND 1");
        });
        builder.HasOne<Retailer>()
            .WithMany()
            .HasForeignKey(entity => entity.RetailerId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<SalesGroup>()
            .WithMany()
            .HasForeignKey(entity => entity.SalesGroupId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<UserAccount>()
            .WithMany()
            .HasForeignKey(entity => entity.CreatedByUserId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<UserAccount>()
            .WithMany()
            .HasForeignKey(entity => entity.ReviewedByUserId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
