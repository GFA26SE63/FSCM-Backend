using System.Text.Json;
using FSCM.Application.Features.DeliveryWaves;
using FSCM.Application.Features.Orders;
using FSCM.Application.Features.Quotes;
using FSCM.Domain.Entities;
using FSCM.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore;

namespace FSCM.Persistence.DeliveryWaves;

public static class BillingSnapshots
{
    internal static DeliveryPriceProjection[] Read(string? json) =>
        json is null ? [] : JsonSerializer.Deserialize<DeliveryPriceProjection[]>(json) ?? [];

    public static async Task<DeliveryPriceProjection[]> ForExecutionAsync(AppDbContext db, Guid orderId, CancellationToken ct)
    {
        var snapshot = await (from child in db.SalesOrderRecords.AsNoTracking()
            join a in db.Set<DeliveryBillingAgreement>() on child.ParentSalesOrderId equals a.SalesOrderId
            where child.Id == orderId
            select new { child.DeliveryWaveId, Json = db.Set<DeliveryBillingRevision>()
                .Where(v => v.SalesOrderId == a.SalesOrderId && v.Revision == a.AcceptedRevision)
                .Select(v => v.PricesJson).SingleOrDefault() }).SingleOrDefaultAsync(ct);
        if (snapshot == null) return [];
        var rows = Read(snapshot.Json).Where(x => x.WaveId == snapshot.DeliveryWaveId).ToArray();
        if (rows.Length == 0 || rows.Any(r => !r.MlorEligible || r.DeliveryDate == null))
            throw OrderOperationException.Conflict("Đợt giao chưa có báo giá hợp lệ được retailer xác nhận.");
        return rows;
    }

    internal static async Task OfferAsync(AppDbContext db, DeliveryPlan plan, DeliveryQuotePricing pricing,
        DateTimeOffset now, CancellationToken ct)
    {
        var a = await db.Set<DeliveryBillingAgreement>().SingleOrDefaultAsync(x => x.SalesOrderId == plan.SalesOrderId, ct);
        if (a == null) return;
        var prices = await pricing.ProjectAsync(plan.SalesOrderId, now, ct);
        if (prices.Where(l => l.DeliveryDate != null).GroupBy(l => l.WaveId).Any(g => g.Sum(l => l.ProjectedAmount) <= 0))
            throw OrderOperationException.Conflict("Tổng giá trị đợt giao phải lớn hơn 0. Hãy kiểm tra giá bán và mức giảm theo hạn dùng.");
        var previous = Read(await db.Set<DeliveryBillingRevision>().Where(x =>
            x.SalesOrderId == plan.SalesOrderId && x.Revision == a.AcceptedRevision)
            .Select(x => x.PricesJson).SingleOrDefaultAsync(ct));
        var executions = await (from wave in db.DeliveryWaves
            join child in db.SalesOrderRecords on wave.ExecutionOrderId equals child.Id
            where wave.DeliveryPlanId == plan.Id && wave.Status != "Cancelled" &&
                child.Status != OrderStatuses.Withdrawn && child.Status != OrderStatuses.QuoteRejected &&
                child.Status != OrderStatuses.QuoteExpired && child.Status != OrderStatuses.DeliveryRejected
            select new { wave.Id, Settled = db.Set<DeliveryInvoice>().Any(x => x.ExecutionOrderId == child.Id) })
            .ToDictionaryAsync(x => x.Id, x => x.Settled, ct);
        var invoiced = await (from i in db.Set<DeliveryInvoice>()
            join l in db.Set<DeliveryInvoiceLine>() on i.Id equals l.InvoiceId
            where i.SalesOrderId == plan.SalesOrderId group l by l.WaveLineId into g
            select new { Id = g.Key, Quantity = g.Sum(x => x.Quantity) }).ToDictionaryAsync(x => x.Id, x => x.Quantity, ct);
        var retained = new List<DeliveryPriceProjection>();
        var pending = new List<DeliveryPriceProjection>();
        foreach (var row in previous)
        {
            var used = !executions.TryGetValue(row.WaveId, out var settled) ? 0 :
                settled ? invoiced.GetValueOrDefault(row.WaveLineId) : row.Quantity;
            if (used > 0) retained.Add(row with { Quantity = used, ProjectedAmount = used * row.CeilingUnitPrice });
            if (used < row.Quantity) pending.Add(row with { Quantity = row.Quantity - used });
        }
        // An inventory substitution alone must not overwrite a signed ceiling.
        static IEnumerable<(Guid, Guid, decimal)> Shape(IEnumerable<DeliveryPriceProjection> lines) =>
            lines.GroupBy(x => (x.WaveId, x.ProductId)).OrderBy(g => g.Key.WaveId).ThenBy(g => g.Key.ProductId)
                .Select(g => (g.Key.WaveId, g.Key.ProductId, g.Sum(x => x.Quantity)));
        if (a.AcceptedRevision != null && Shape(pending).SequenceEqual(Shape(prices)) && !plan.RequiresReconfirmation)
        {
            a.OfferedRevision = a.AcceptedRevision;
            return;
        }
        if (a.AcceptedRevision != null)
        {
            prices = DeliveryPriceRules.Rebook(pending, prices);
            plan.RequiresReconfirmation = true;
        }
        a.OfferedRevision = plan.Version + 1;
        db.Add(new DeliveryBillingRevision
        {
            SalesOrderId = a.SalesOrderId, Revision = a.OfferedRevision.Value, OfferedAt = now,
            PricesJson = JsonSerializer.Serialize(retained.Concat(prices))
        });
    }

    internal static async Task AcceptAsync(AppDbContext db, SalesOrder root, Guid actor, DateTimeOffset now, CancellationToken ct)
    {
        var agreement = await db.Set<DeliveryBillingAgreement>().SingleOrDefaultAsync(x => x.SalesOrderId == root.Id, ct);
        if (agreement == null) return;
        var offer = await db.Set<DeliveryBillingRevision>().SingleOrDefaultAsync(x =>
            x.SalesOrderId == root.Id && x.Revision == agreement.OfferedRevision, ct)
            ?? throw OrderOperationException.Conflict("Lịch giao chưa có báo giá đã duyệt.");
        if (Read(offer.PricesJson).Any(x => x.SourceKind != "Unscheduled" && !x.MlorEligible))
            throw OrderOperationException.Conflict("Lô hàng không đáp ứng hạn dùng tối thiểu.");
        if (agreement.PurchaseOrderId == null)
        {
            var po = new PurchaseOrder
            {
                Id = Guid.NewGuid(), SalesOrderId = root.Id, PurchaseOrderCode = await BusinessDocumentNumbers.NextCodeAsync(db, "PO", now, ct),
                Status = PurchaseOrderStatuses.Issued, PaymentMethod = "PerDelivery",
                IssuedAt = now, IssuedByUserId = actor, CreatedAt = now, UpdatedAt = now, Version = 1
            };
            db.Add(po);
            agreement.PurchaseOrderId = po.Id;
            db.OrderStatusHistoryRecords.Add(new() { Id = Guid.NewGuid(), SalesOrderId = root.Id,
                FromStatus = root.Status, ToStatus = OrderStatuses.ConvertedToPo, ChangedAt = now, ChangedByUserId = actor,
                Reason = $"Retailer xác nhận lịch và giá trần theo {po.PurchaseOrderCode}." });
            root.Status = OrderStatuses.ConvertedToPo;
            root.Version++;
            root.UpdatedAt = now;
        }
        agreement.AcceptedRevision = offer.Revision;
        offer.AcceptedBy = actor;
        offer.AcceptedAt = now;
    }
}
