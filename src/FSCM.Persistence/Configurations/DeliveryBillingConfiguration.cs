using FSCM.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FSCM.Persistence.Configurations;

public sealed class DeliveryBillingConfiguration : IEntityTypeConfiguration<DeliveryBillingAgreement>,
    IEntityTypeConfiguration<DeliveryBillingRevision>, IEntityTypeConfiguration<DeliveryInvoice>,
    IEntityTypeConfiguration<DeliveryInvoiceLine>
{
    public void Configure(EntityTypeBuilder<DeliveryBillingAgreement> b)
    {
        b.ToTable("DELIVERY_BILLING_AGREEMENT");
        b.HasKey(x => x.SalesOrderId);
        b.HasOne<SalesOrder>().WithMany().HasForeignKey(x => x.SalesOrderId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<PurchaseOrder>().WithMany().HasForeignKey(x => x.PurchaseOrderId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => x.PurchaseOrderId).IsUnique();
    }

    public void Configure(EntityTypeBuilder<DeliveryBillingRevision> b)
    {
        b.ToTable("DELIVERY_BILLING_REVISION");
        b.HasKey(x => new { x.SalesOrderId, x.Revision });
        b.HasOne<DeliveryBillingAgreement>().WithMany().HasForeignKey(x => x.SalesOrderId).OnDelete(DeleteBehavior.Restrict);
        b.Property(x => x.PricesJson).HasColumnType("jsonb");
    }

    public void Configure(EntityTypeBuilder<DeliveryInvoice> b)
    {
        b.ToTable("DELIVERY_INVOICE", t => t.HasCheckConstraint("CK_DELIVERY_INVOICE_Amount", "\"Amount\" >= 0"));
        b.HasKey(x => x.Id);
        b.HasIndex(x => x.InvoiceCode).IsUnique();
        b.HasIndex(x => x.ExecutionOrderId).IsUnique();
        b.HasIndex(x => x.PaymentId).IsUnique();
        b.HasOne<Payment>().WithMany().HasForeignKey(x => x.PaymentId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<DeliveryBillingAgreement>().WithMany().HasForeignKey(x => x.SalesOrderId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<SalesOrder>().WithMany().HasForeignKey(x => x.ExecutionOrderId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<PurchaseOrder>().WithMany().HasForeignKey(x => x.PurchaseOrderId).OnDelete(DeleteBehavior.Restrict);
        b.HasMany(x => x.Lines).WithOne().HasForeignKey(x => x.InvoiceId).OnDelete(DeleteBehavior.Restrict);
    }

    public void Configure(EntityTypeBuilder<DeliveryInvoiceLine> b)
    {
        b.ToTable("DELIVERY_INVOICE_LINE", t => t.HasCheckConstraint("CK_DELIVERY_INVOICE_LINE_Price",
            """ "Quantity" > 0 AND "Amount" >= 0 AND "UnitPrice" >= 0 AND "UnitPrice" = LEAST("CeilingUnitPrice", "ActualUnitPrice") """));
        b.HasKey(x => x.Id);
        b.HasOne<Shipment>().WithMany().HasForeignKey(x => x.ShipmentId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ReceiptConfirmation>().WithMany().HasForeignKey(x => x.ReceiptConfirmationId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<SalesOrderLine>().WithMany().HasForeignKey(x => x.SalesOrderLineId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Batch>().WithMany().HasForeignKey(x => x.BatchId).OnDelete(DeleteBehavior.Restrict);
    }
}
