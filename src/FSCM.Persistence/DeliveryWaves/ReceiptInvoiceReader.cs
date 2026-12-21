using FSCM.Application.Features.DeliveryWaves;
using FSCM.Domain.Entities;
using FSCM.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore;

namespace FSCM.Persistence.DeliveryWaves;

public static class ReceiptInvoiceReader
{
    // Reuse the same SO ownership / sales-group scope as the billing panel. Filter before paging.
    public static IQueryable<ReceiptInvoiceRead> Query(AppDbContext db, Guid actor, string role) =>
        from invoice in db.Set<DeliveryInvoice>().AsNoTracking()
        join root in DeliveryBillingReader.Visible(db, actor, role) on invoice.SalesOrderId equals root.Id
        join execution in db.SalesOrderRecords on invoice.ExecutionOrderId equals execution.Id
        join po in db.PurchaseOrderRecords on invoice.PurchaseOrderId equals po.Id
        join payment in db.PaymentRecords on invoice.PaymentId equals payment.Id
        select new ReceiptInvoiceRead
        {
            Id = invoice.Id, InvoiceCode = invoice.InvoiceCode, SalesOrderId = root.Id, SalesOrderCode = root.OrderCode,
            PurchaseOrderId = po.Id, PurchaseOrderCode = po.PurchaseOrderCode, ExecutionOrderId = execution.Id,
            DocumentCode = execution.OrderCode, RetailerCode = root.RetailerCodeSnapshot, RetailerName = root.RetailerNameSnapshot,
            IssuedAt = invoice.IssuedAt, PaymentMethod = payment.Method, PaymentStatus = payment.Status,
            Amount = invoice.Amount, AdjustedObligation = payment.AdjustedAmount, PaidAmount = payment.ConfirmedAmount
        };

    public static async Task<InvoicePrintDocument?> DocumentAsync(AppDbContext db, Guid orderId, Guid invoiceId,
        Guid actor, string role, CancellationToken ct)
    {
        var header = await Query(db, actor, role).SingleOrDefaultAsync(i => i.Id == invoiceId &&
            (i.SalesOrderId == orderId || i.ExecutionOrderId == orderId), ct);
        if (header is null) return null;
        var lines = await db.Set<DeliveryInvoiceLine>().AsNoTracking().Where(l => l.InvoiceId == invoiceId)
            .OrderBy(l => l.Sku).ThenBy(l => l.BatchCode).ThenBy(l => l.Id)
            .Select(l => new DeliveryInvoiceItemView(l.ProductId, l.Sku, l.BatchCode, l.Quantity, l.RemainingPercent,
                l.CeilingUnitPrice, l.ActualUnitPrice, l.UnitPrice, l.Amount)).ToArrayAsync(ct);
        return new(header, lines);
    }
}
