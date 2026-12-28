using System.Text.Json;
using FSCM.Application.Features.DeliveryWaves;
using FSCM.Application.Features.Orders;
using FSCM.Application.Features.Payments;
using FSCM.Application.Features.Refunds;
using FSCM.Application.Features.Shipments;
using FSCM.Domain.Entities;
using FSCM.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore;

namespace FSCM.Persistence.Shipments;

// Runs inside the transaction closing the last delivery part. One DO can have multiple
// warehouse parts, vehicle attempts and PODs, but never more than one internal invoice.
public static class DeliveryInvoiceWriter
{
    private sealed record Proof(Guid ShipmentId, Guid? ReceiptId, Guid BatchId, Guid LineId,
        DateTimeOffset At, decimal Quantity, Guid? AllocationId = null);

    // Stopping one warehouse part does not settle its estimated value independently.
    // If it is the last part, report the single settlement computed across the DO.
    internal static async Task<(decimal DebtOffset, decimal Refund, Guid? RefundId)> ClosePartAsync(
        AppDbContext db, SalesOrder order, Guid actor, DateTimeOffset now, CancellationToken ct)
    {
        if (order.Status is not (OrderStatuses.Delivered or OrderStatuses.DeliveryRejected)) return (0, 0, null);
        var before = await db.PaymentRecords.AsNoTracking().SingleAsync(p => p.SalesOrderId == order.Id, ct);
        await SettleAsync(db, order.Id, actor, now, ct);
        var amount = await db.PaymentRecords.Where(p => p.Id == before.Id).Select(p => p.AdjustedAmount).SingleAsync(ct);
        var key = $"pod-credit:{order.Id:N}";
        var refund = await db.ManualRefundRecords.SingleOrDefaultAsync(r => r.PaymentId == before.Id && r.CreateOperationKey == key, ct);
        var offset = Math.Max(0, before.AdjustedAmount - before.ConfirmedAmount) - Math.Max(0, amount - before.ConfirmedAmount);
        return (Math.Max(0, offset), refund?.Amount ?? 0, refund?.Id);
    }

    public static async Task SettleAsync(AppDbContext db, Guid id, Guid actor, DateTimeOffset now, CancellationToken ct)
    {
        var order = await db.SalesOrderRecords.SingleAsync(x => x.Id == id, ct);
        if (order.ParentSalesOrderId is not Guid root ||
            order.Status is not (OrderStatuses.Delivered or OrderStatuses.DeliveryRejected)) return;
        var po = await db.Set<DeliveryBillingAgreement>().Where(x => x.SalesOrderId == root)
            .Select(x => x.PurchaseOrderId).SingleOrDefaultAsync(ct);
        if (po == null || await db.Set<DeliveryInvoice>().AnyAsync(x => x.ExecutionOrderId == id, ct)) return;
        if (db.Database.CurrentTransaction == null)
            throw new InvalidOperationException("POD settlement requires the delivery transaction.");
        var payment = await db.PaymentRecords.SingleAsync(p => p.SalesOrderId == id, ct);
        if (await db.AuditLogRecords.AnyAsync(log => log.EntityId == payment.Id &&
            log.EntityName == nameof(Payment) && log.Action == "DeliverySettled", ct)) return;
        var invoice = new DeliveryInvoice { Id = Guid.NewGuid(), SalesOrderId = root, ExecutionOrderId = id,
            PurchaseOrderId = po.Value, PaymentId = payment.Id, IssuedAt = now };
        var lines = await db.SalesOrderLineRecords.Where(x => x.SalesOrderId == id).ToDictionaryAsync(x => x.Id, ct);
        var lineIds = lines.Keys.ToArray();
        var allocations = await db.AllocationRecords.AsNoTracking().Where(x => lineIds.Contains(x.SalesOrderLineId) &&
            x.BillingPricePartsJson != null && x.Status != "Released").OrderBy(x => x.AllocationSequence).ThenBy(x => x.Id).ToArrayAsync(ct);
        var parts = await db.ShipmentRecords.AsNoTracking().Where(x => x.SalesOrderId == id && x.ReplacementCaseId == null).ToArrayAsync(ct);
        var proofs = await ProofsAsync(db, id, parts, ct);
        var batchIds = proofs.Select(x => x.BatchId).Distinct().ToArray();
        var batches = await db.BatchRecords.AsNoTracking().Where(x => batchIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);
        var listIds = parts.Where(x => x.PickingListId.HasValue).Select(x => x.PickingListId!.Value).ToArray();
        var picks = await db.PickingItemRecords.AsNoTracking().Where(p => listIds.Contains(p.PickingListId))
            .Select(p => new { p.PickingListId, p.AllocationId, p.SourceBatchId }).ToArrayAsync(ct);
        Dictionary<Guid, decimal> used = [];
        foreach (var proof in proofs.OrderBy(x => x.At).ThenBy(x => x.ShipmentId).ThenBy(x => x.BatchId))
        {
            var shipment = parts.Single(s => s.Id == proof.ShipmentId);
            var batch = batches[proof.BatchId];
            if (!lines.TryGetValue(proof.LineId, out var line) || batch.ProductId != line.ProductId)
                throw ShipmentOperationException.Conflict("SKU của lô thực nhận không khớp với DO.");
            var remaining = proof.Quantity;
            // An accepted lot swap changes the picked lot but keeps the allocation's original lot and locked price.
            var eligible = allocations.Where(a => a.SalesOrderLineId == proof.LineId &&
                (proof.AllocationId.HasValue ? a.Id == proof.AllocationId :
                 shipment.PickingListId.HasValue
                    ? picks.Any(p => p.PickingListId == shipment.PickingListId && p.AllocationId == a.Id && p.SourceBatchId == proof.BatchId)
                    : a.BatchId == proof.BatchId));
            foreach (var allocation in eligible)
            {
                var offset = used.GetValueOrDefault(allocation.Id);
                var take = Math.Min(remaining, allocation.AllocatedQuantity - offset);
                if (take <= 0) continue;
                foreach (var price in DeliveryPriceRules.ReceiptParts(allocation, take, batch.ExpirationDate, proof.At, offset))
                {
                    if (!price.MlorEligible)
                        throw ShipmentOperationException.Conflict($"Lô {batch.BatchCode} không đạt hạn dùng tối thiểu. Ghi nhận ngoại lệ giao hàng.");
                    invoice.Lines.Add(new() { Id = Guid.NewGuid(), InvoiceId = invoice.Id, ShipmentId = proof.ShipmentId,
                        ReceiptConfirmationId = proof.ReceiptId, SalesOrderLineId = line.Id, ProductId = line.ProductId,
                        WaveLineId = price.WaveLineId, Sku = line.SkuSnapshot, BatchId = batch.Id, BatchCode = batch.BatchCode,
                        Quantity = price.Quantity, RemainingPercent = price.RemainingPercent, ActualUnitPrice = price.ActualUnitPrice,
                        CeilingUnitPrice = price.CeilingUnitPrice, UnitPrice = price.UnitPrice, Amount = price.Amount });
                }
                used[allocation.Id] = offset + take;
                remaining -= take;
            }
            if (remaining != 0) throw ShipmentOperationException.Conflict("Không đủ phần phân bổ đã khóa giá cho số lượng thực nhận.");
        }
        invoice.Amount = invoice.Lines.Sum(l => l.Amount);
        if (invoice.Lines.Count > 0)
        {
            invoice.InvoiceCode = await BusinessDocumentNumbers.NextCodeAsync(db, "INV", now, ct);
            db.Add(invoice);
        }
        var oldAmount = payment.AdjustedAmount;
        // A PO ceiling may be higher than the lot estimate at pick time. Keep prepayments
        // and prior collections as facts. Never turn an overpayment into a negative debt.
        payment.Amount = Math.Max(payment.Amount, invoice.Amount);
        payment.AdjustedAmount = invoice.Amount;
        payment.Status = invoice.Lines.Count == 0 && payment.ConfirmedAmount == 0 ? PaymentStatuses.Cancelled :
            payment.ConfirmedAmount >= invoice.Amount ? PaymentStatuses.Paid :
            payment.ConfirmedAmount > 0 ? PaymentStatuses.PartiallyPaid : PaymentStatuses.Unpaid;
        payment.PaidDate = payment.Status == PaymentStatuses.Paid ? payment.PaidDate ??
            DateOnly.FromDateTime(now.ToOffset(TimeSpan.FromHours(7)).DateTime) : null;
        if (invoice.Lines.Count == 0)
        {
            payment.DeliveredDate = payment.DueDate = null;
            if (order.Status != OrderStatuses.DeliveryRejected)
            {
                db.OrderStatusHistoryRecords.Add(new() { Id = Guid.NewGuid(), SalesOrderId = id,
                    FromStatus = order.Status, ToStatus = OrderStatuses.DeliveryRejected, ChangedByUserId = actor,
                    Reason = "Không có thùng đạt yêu cầu trên POD. Không phát hành hóa đơn.", ChangedAt = now });
                order.Status = OrderStatuses.DeliveryRejected;
                order.Version++;
                order.UpdatedAt = now;
            }
        }
        payment.UpdatedAt = now;
        payment.Version++;
        var pending = await db.ManualRefundRecords.Where(r => r.PaymentId == payment.Id)
            .SumAsync(r => (decimal?)r.Amount, ct) ?? 0;
        var excess = payment.ConfirmedAmount - invoice.Amount - pending;
        if (excess > 0)
        {
            var key = $"pod-credit:{id:N}";
            db.ManualRefundRecords.Add(new ManualRefund { Id = Guid.NewGuid(), SalesOrderId = id, PaymentId = payment.Id,
                Code = await BusinessDocumentNumbers.NextCodeAsync(db, "HT", now, ct), Amount = excess,
                Recipient = order.RetailerNameSnapshot, Reason = $"Chênh lệch tiền trả trước sau đối chiếu POD của {order.OrderCode}",
                Status = RefundStatuses.PendingRefund, CreateOperationKey = key, CreateRequestHash = DeliveryOperationsRules.Hash(key),
                CreatedByUserId = actor, CreatedAt = now, UpdatedAt = now, Version = 1 });
        }
        if (lines.Values.Any(l => invoice.Lines.Where(i => i.SalesOrderLineId == l.Id).Sum(i => i.Quantity) < l.OrderedQuantity))
        {
            var plan = await db.DeliveryPlans.SingleAsync(p => p.SalesOrderId == root, ct);
            plan.IsManuallyAdjusted = false;
            plan.ShortageDisposition = "Backorder";
            plan.Version++;
            plan.UpdatedAt = now;
        }
        db.AuditLogRecords.Add(new AuditLog { Id = Guid.NewGuid(), EntityId = payment.Id, EntityName = nameof(Payment),
            Action = "DeliverySettled", UserAccountId = actor, CreatedAt = now,
            OldValues = JsonSerializer.Serialize(new { AdjustedAmount = oldAmount }),
            NewValues = JsonSerializer.Serialize(new { invoice.InvoiceCode, invoice.Amount, payment.ConfirmedAmount,
                Credit = Math.Max(0, excess), payment.Status }) });
        await db.SaveChangesAsync(ct);
        await DeliveryWaves.DeliveryBillingReader.SyncPurchaseAsync(db, root, now, ct);
    }

    private static async Task<List<Proof>> ProofsAsync(AppDbContext db, Guid id, Shipment[] shipments, CancellationToken ct)
    {
        var rows = await (from receipt in db.ReceiptConfirmationRecords
            join item in db.ReceiptConfirmationItemRecords on receipt.Id equals item.ReceiptConfirmationId
            where receipt.SalesOrderId == id && receipt.ShipmentId != null && item.SalesOrderLineId != null
            select new Proof(receipt.ShipmentId!.Value, receipt.Id, item.BatchId, item.SalesOrderLineId!.Value,
                receipt.ConfirmedAt, item.ReceivedQuantity - item.DamagedQuantity)).ToArrayAsync(ct);
        var proofs = new List<Proof>();
        foreach (var part in shipments.Where(s => s.RetryOfShipmentId == null))
        {
            var reattempts = shipments.Where(s => s.RetryOfShipmentId == part.Id).ToArray();
            var retry = reattempts.Length > 0 ? await RedeliveryAllocations.ReadAsync(db, part, ct) : null;
            foreach (var shipment in reattempts.Prepend(part))
            {
                // A final scan can include cartons accepted on an earlier attempt. Use their
                // original times and remove them from the cumulative scan before pricing.
                var scanned = rows.Where(r => r.ShipmentId == shipment.Id).ToList();
                var accepted = new List<Proof>();
                if (shipment.DeliveryOutcomeJson != null)
                {
                    using var log = JsonDocument.Parse(shipment.DeliveryOutcomeJson);
                    foreach (var attempt in log.RootElement.GetProperty("Attempts").EnumerateArray())
                    foreach (var carton in attempt.GetProperty("Cartons").EnumerateArray())
                    {
                        if (carton.GetProperty("Disposition").GetString() != "Accepted") continue;
                        accepted.Add(new(shipment.Id, null, carton.GetProperty("BatchId").GetGuid(),
                            carton.GetProperty("OrderLineId").GetGuid(), attempt.GetProperty("Summary").GetProperty("RecordedAt").GetDateTimeOffset(),
                            carton.GetProperty("Quantity").GetDecimal()));
                    }
                }
                var slices = retry?.Labels.Where(l => l.ShipmentId == shipment.Id && l.Received).ToList() ?? [];
                var used = new Dictionary<RedeliveryLabelAllocation, decimal>();
                foreach (var proof in accepted.Concat(scanned.Select(s => s with
                {
                    Quantity = s.Quantity - accepted.Where(a => a.BatchId == s.BatchId && a.LineId == s.LineId).Sum(a => a.Quantity)
                })).Where(p => p.Quantity > 0))
                {
                    if (shipment.RetryOfShipmentId == null) { proofs.Add(proof); continue; }
                    var needed = proof.Quantity;
                    foreach (var slice in slices.Where(s => s.Label.BatchId == proof.BatchId))
                    {
                        var allocationId = slice.Allocation.AllocationId;
                        var skip = used.GetValueOrDefault(slice);
                        var take = Math.Min(needed, Math.Max(0, slice.Allocation.Quantity - skip));
                        if (take == 0) continue;
                        proofs.Add(proof with { Quantity = take, AllocationId = allocationId });
                        used[slice] = skip + take;
                        needed -= take;
                    }
                    if (needed > 0) throw ShipmentOperationException.Conflict("Thiếu truy vết phân bổ của lô giao bù.");
                }
            }
        }
        return proofs;
    }
}
