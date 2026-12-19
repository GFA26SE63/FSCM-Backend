using System.Text.Json;
using FSCM.Application.Features.Complaints;
using FSCM.Application.Features.Inventory;
using FSCM.Application.Features.Orders;
using FSCM.Application.Features.Payments;
using FSCM.Application.Features.Picking;
using FSCM.Application.Features.Refunds;
using FSCM.Application.Features.Shipments;
using FSCM.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace FSCM.Persistence.WarehouseWork;

public sealed record ProposeBackorderStopRequest(int ExpectedVersion, string Reason);
public sealed record DecideBackorderStopRequest(bool Accepted);
public sealed record BackorderStopLine(string Sku, string? BatchCode, decimal Quantity, decimal LockedAmount);
public sealed record BackorderStopOffer(Guid Id, Guid OrderId, Guid DocumentId, Guid ShipmentId,
    int DocumentVersion, string DocumentCode, string WarehouseCode, string Reason, BackorderStopLine[] Lines);
public sealed record BackorderStopDecision(Guid OfferId, bool Accepted, decimal DebtOffset, decimal Refund, Guid? RefundId);

public sealed partial class WarehouseWorkService
{
    private const string BackorderStopProposed = "PickingBackorderStopProposed";
    private const string BackorderStopDecided = "PickingBackorderStopDecided";
    private sealed record BackorderLine(WarehouseDocumentLine Line, PickingItem Item, Allocation Allocation);

    public Task<BackorderStopOffer> ProposeBackorderStopAsync(Guid documentId, ProposeBackorderStopRequest request,
        Guid actor, string role, CancellationToken ct) => Atomic(async () =>
    {
        RequireBackorderOperator(role);
        var document = await Find(documentId, ct);
        await Access(document.WarehouseId, actor, role, ct);
        var (shipment, rows) = await LoadUnpickedBackorderAsync(document, ct);
        var reason = ShortageReason(request.Reason);
        var existing = (await PendingBackorderStopsAsync(shipment.SalesOrderId, ct))
            .SingleOrDefault(row => row.DocumentId == documentId);
        if (existing?.Reason == reason && (request.ExpectedVersion == existing.DocumentVersion ||
                request.ExpectedVersion == existing.DocumentVersion - 1))
            return existing;
        Version(document, request.ExpectedVersion);
        document.Version++;
        var warehouseCode = await db.WarehouseRecords.Where(row => row.Id == document.WarehouseId)
            .Select(row => row.Code).SingleAsync(ct);
        var offer = new BackorderStopOffer(Guid.NewGuid(), shipment.SalesOrderId, document.Id, shipment.Id,
            document.Version, document.Code, warehouseCode, reason, rows.Select(row =>
                new BackorderStopLine(row.Line.Sku, row.Line.BatchCode, row.Line.Quantity, row.Allocation.NetAmount)).ToArray());
        db.AuditLogRecords.Add(new AuditLog
        {
            Id = offer.Id, EntityName = nameof(SalesOrder), EntityId = offer.OrderId, Action = BackorderStopProposed,
            Reason = reason, NewValues = JsonSerializer.Serialize(offer), UserAccountId = actor, CreatedAt = clock.GetUtcNow()
        });
        await db.SaveChangesAsync(ct);
        return offer;
    }, ct);

    public async Task<BackorderStopOffer[]> ListBackorderStopsAsync(Guid orderId, Guid actor, string role, CancellationToken ct)
    {
        await RequireRetailerOrderAsync(orderId, actor, role, ct);
        return await PendingBackorderStopsAsync(orderId, ct);
    }

    public Task<BackorderStopDecision> DecideBackorderStopAsync(Guid orderId, Guid offerId, DecideBackorderStopRequest request,
        Guid actor, string role, PaymentService payments, IPaymentPlanService paymentPlan, RefundService refunds,
        CancellationToken ct) => Atomic(async () =>
    {
        await RequireRetailerOrderAsync(orderId, actor, role, ct);
        var prior = (await ReadBackorderDecisionsAsync(orderId, ct)).SingleOrDefault(row => row.OfferId == offerId);
        if (prior is not null)
        {
            if (prior.Accepted != request.Accepted)
                throw PickingOperationException.Conflict("Retailer đã quyết định đề xuất này.");
            return prior;
        }
        var offer = (await PendingBackorderStopsAsync(orderId, ct)).SingleOrDefault(row => row.Id == offerId)
            ?? throw PickingOperationException.Conflict("Đề xuất đã đổi hoặc phần chờ giao bù đã được xử lý.");
        var document = await Find(offer.DocumentId, ct);
        var (shipment, rows) = await LoadUnpickedBackorderAsync(document, ct);
        var decision = new BackorderStopDecision(offerId, request.Accepted, 0, 0, null);
        document.Version++;
        if (request.Accepted)
            decision = await SettleBackorderStopAsync(document, shipment, rows, offer, actor, role, payments, paymentPlan, refunds, ct);
        db.AuditLogRecords.Add(new AuditLog
        {
            Id = Guid.NewGuid(), EntityName = nameof(SalesOrder), EntityId = orderId, Action = BackorderStopDecided,
            Reason = request.Accepted ? "Retailer đồng ý dừng phần giao bù" : "Retailer chọn tiếp tục chờ giao bù",
            NewValues = JsonSerializer.Serialize(decision), UserAccountId = actor, CreatedAt = clock.GetUtcNow()
        });
        await db.SaveChangesAsync(ct);
        return decision;
    }, ct);

    private async Task<BackorderStopDecision> SettleBackorderStopAsync(WarehouseDocument document, Shipment shipment,
        BackorderLine[] rows, BackorderStopOffer offer, Guid actor, string role, PaymentService payments,
        IPaymentPlanService paymentPlan, RefundService refunds, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var order = await db.SalesOrderRecords.SingleAsync(row => row.Id == shipment.SalesOrderId, ct);
        var deliveryBilling = order.ParentSalesOrderId != null &&
            await db.Set<DeliveryBillingAgreement>().AnyAsync(a => a.SalesOrderId == order.ParentSalesOrderId, ct);
        if (deliveryBilling && order.ParentSalesOrderId is Guid root)
        {
            var plan = await db.DeliveryPlans.SingleAsync(p => p.SalesOrderId == root, ct);
            foreach (var group in rows.GroupBy(r => r.Line.ProductId))
                db.Add(new DeliveryDemandCancellation { Id = Guid.NewGuid(), DeliveryPlanId = plan.Id,
                    ProductId = group.Key, Quantity = group.Sum(r => r.Line.Quantity), ActorUserId = actor,
                    Source = "BackorderStop", Reason = offer.Reason, CreatedAt = now });
        }
        var list = await db.PickingListRecords.SingleAsync(row => row.Id == shipment.PickingListId, ct);

        foreach (var row in rows)
        {
            var hold = await db.ReservationRecords.SingleAsync(item => item.AllocationId == row.Allocation.Id, ct);
            if (hold.Status != ReservationStatuses.Active || hold.Quantity != row.Line.Quantity ||
                hold.BatchId != row.Item.SourceBatchId)
                throw PickingOperationException.Conflict("Giữ tồn đã thay đổi. Cần đối soát phiếu chờ giao bù.");
            var balance = await db.InventoryBalanceRecords.SingleAsync(item => item.BatchId == hold.BatchId, ct);
            if (balance.ReservedQuantity < hold.Quantity)
                throw PickingOperationException.Conflict("Số giữ tồn không đủ để giải phóng.");
            MoveLotHold(document, balance, row.Line.ProductId, -hold.Quantity, actor);
            hold.Status = ReservationStatuses.Released;
            hold.ReleasedAt = now;
            row.Item.Status = PickingItemStatuses.Cancelled;
            await WithdrawLotOfferAsync(row.Line.Id, actor, "Retailer đồng ý dừng phần giao bù", ct);
        }
        document.Status = "Cancelled";
        list.Status = PickingListStatuses.Cancelled;
        list.Version++;
        list.UpdatedAt = now;
        shipment.Status = ShipmentStatuses.ClosedUndelivered;
        shipment.ExceptionReason = $"Retailer đồng ý dừng giao bù. {offer.Reason}";
        shipment.Version++;
        shipment.UpdatedAt = now;
        var expectedWarehouses = await db.PickingListRecords.AsNoTracking()
            .Where(row => db.PurchaseOrderRecords.Any(po => po.Id == row.PurchaseOrderId && (row.ExecutionOrderId ?? po.SalesOrderId) == order.Id) &&
                db.PickingItemRecords.Any(item => item.PickingListId == row.Id && item.Status != PickingItemStatuses.Cancelled))
            .Select(row => row.WarehouseId).Distinct().ToArrayAsync(ct);
        var siblings = await db.ShipmentRecords.AsNoTracking().Where(row => row.SalesOrderId == order.Id &&
            row.Id != shipment.Id && row.ReplacementCaseId == null && row.RetryOfShipmentId == null).ToArrayAsync(ct);
        if (order.Status is not (OrderStatuses.Delivered or OrderStatuses.Completed or OrderStatuses.DeliveryRejected) &&
            expectedWarehouses.All(id => id == shipment.WarehouseId || siblings.Any(row => row.WarehouseId == id)) &&
            siblings.All(row => row.Status is ShipmentStatuses.Received or ShipmentStatuses.ClosedUndelivered ||
                row.Status == ShipmentStatuses.Exception && row.ReceivedAt.HasValue))
        {
            var previous = order.Status;
            order.Status = OrderStatuses.AfterAllPartsClosed(shipment.ReceivedQuantity + siblings.Sum(row => row.ReceivedQuantity));
            order.Version++;
            order.UpdatedAt = now;
            // A rejected order has no delivery date, so no payment due date starts.
            if (order.Status == OrderStatuses.Delivered)
                await paymentPlan.CreateForDeliveredOrderAsync(order, actor, now, ct);
            db.OrderStatusHistoryRecords.Add(new OrderStatusHistory
            {
                Id = Guid.NewGuid(), SalesOrderId = order.Id, FromStatus = previous, ToStatus = order.Status,
                ChangedByUserId = actor, ChangedAt = now, Reason = "Retailer đã nhận hoặc đồng ý dừng mọi phần giao còn lại."
            });
        }
        await db.SaveChangesAsync(ct);
        if (deliveryBilling)
        {
            var result = await Shipments.DeliveryInvoiceWriter.ClosePartAsync(db, order, actor, now, ct);
            return new BackorderStopDecision(offer.Id, true, result.DebtOffset, result.Refund, result.RefundId);
        }
        var amount = rows.Sum(row => row.Allocation.NetAmount);
        var before = await payments.GetByOrderAsync(order.Id, actor, role, ct, reconcilePrepaid: false);
        var split = RequestSettlement.Calculate(amount, before.AdjustedAmount, before.ConfirmedAmount, before.RefundedAmount);
        var reason = $"Ngừng giao bù {document.Code}: {offer.Reason}";
        if (amount > 0)
        {
            var current = await payments.GetByOrderAsync(order.Id, actor, role, ct, reconcilePrepaid: false);
            await payments.AdjustReceivableAsync(order.Id, new(amount, reason, current.Version),
                $"backorder-stop:{offer.Id:N}", actor, role, ct, closedUndeliveredShipment: true);
        }
        Guid? refundId = null;
        if (split.Refund > 0)
        {
            var recipient = await db.RetailerRecords.Where(row => row.Id == order.RetailerId).Select(row => row.Name).SingleAsync(ct);
            var refund = await refunds.CreateAsync(new(order.Id, split.Refund, recipient, reason),
                $"backorder-refund:{offer.Id:N}", actor, role, ct);
            refundId = refund.Id;
        }
        return new BackorderStopDecision(offer.Id, true, split.DebtOffset, split.Refund, refundId);
    }

    private async Task<(Shipment Shipment, BackorderLine[] Lines)> LoadUnpickedBackorderAsync(WarehouseDocument document, CancellationToken ct)
    {
        EnsureOpenOrderPicking(document);
        var rows = await (from line in Lines
                          join item in db.PickingItemRecords on line.PickingItemId equals (Guid?)item.Id
                          join allocation in db.AllocationRecords on item.AllocationId equals allocation.Id
                          where line.DocumentId == document.Id
                          orderby line.Sku, line.Id
                          select new BackorderLine(line, item, allocation)).ToArrayAsync(ct);
        var listIds = rows.Select(row => row.Item.PickingListId).Distinct().ToArray();
        if (listIds.Length != 1 || rows.Any(row => row.Item.PickedQuantity != 0 || row.Item.RequestedQuantity != row.Line.Quantity))
            throw PickingOperationException.Conflict("Chỉ dừng phần chờ giao bù chưa soạn. Nếu đã soạn một phần, hãy tách phần thiếu tiếp.");
        var shipment = await db.ShipmentRecords.SingleOrDefaultAsync(row => row.PickingListId == listIds[0] &&
            row.BackorderPart > 0 && row.Status == ShipmentStatuses.WaitingToPick && row.WarehouseId == document.WarehouseId, ct)
            ?? throw PickingOperationException.Conflict("Phiếu chưa có phần chờ giao bù đủ điều kiện dừng.");
        return (shipment, rows);
    }

    private async Task<BackorderStopOffer[]> PendingBackorderStopsAsync(Guid orderId, CancellationToken ct)
    {
        var offers = await db.AuditLogRecords.AsNoTracking().Where(row => row.EntityName == nameof(SalesOrder) &&
                row.EntityId == orderId && row.Action == BackorderStopProposed)
            .Select(row => row.NewValues!).ToArrayAsync(ct);
        if (offers.Length == 0) return [];
        var parsed = offers.Select(row => JsonSerializer.Deserialize<BackorderStopOffer>(row)!).ToArray();
        var ids = parsed.Select(row => row.DocumentId).Distinct().ToArray();
        var live = await Documents.AsNoTracking().Where(row => ids.Contains(row.Id) && row.Status == "Open")
            .ToDictionaryAsync(row => row.Id, row => row.Version, ct);
        return parsed.Where(row => live.TryGetValue(row.DocumentId, out var version) &&
            version == row.DocumentVersion).ToArray();
    }

    private async Task<BackorderStopDecision[]> ReadBackorderDecisionsAsync(Guid orderId, CancellationToken ct)
    {
        var rows = await db.AuditLogRecords.AsNoTracking().Where(row => row.EntityName == nameof(SalesOrder) &&
                row.EntityId == orderId && row.Action == BackorderStopDecided)
            .Select(row => row.NewValues!).ToArrayAsync(ct);
        return rows.Select(row => JsonSerializer.Deserialize<BackorderStopDecision>(row)!).ToArray();
    }
}
