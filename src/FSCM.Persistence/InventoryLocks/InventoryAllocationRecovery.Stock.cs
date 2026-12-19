using System.Text.Json;
using FSCM.Application.Features.Inventory;
using FSCM.Application.Features.DeliveryWaves;
using FSCM.Application.Features.InventoryLocks;
using FSCM.Application.Features.Orders;
using FSCM.Application.Features.Picking;
using FSCM.Application.Features.Quotes;
using FSCM.Application.Features.Shipments;
using FSCM.Domain.Entities;
using FSCM.Persistence.WarehouseWork;
using Microsoft.EntityFrameworkCore;

namespace FSCM.Persistence.InventoryLocks;

public sealed partial class InventoryAllocationRecovery
{
    private async Task<bool> CanChangeAsync(Guid[] allocationIds, CancellationToken ct)
    {
        var items = await db.PickingItemRecords.Where(row => allocationIds.Contains(row.AllocationId)).ToArrayAsync(ct);
        if (items.Any(row => row.PickedQuantity > 0 || row.StockOutBatchId.HasValue)) return false;
        var ids = items.Select(row => row.Id).ToArray();
        return !await (from line in db.WarehouseDocumentLines
                       join doc in db.WarehouseDocuments on line.DocumentId equals doc.Id
                       where ids.Contains(line.PickingItemId ?? Guid.Empty) && doc.Status != "Cancelled" &&
                           (doc.Status != "Open" || doc.PostedAt != null || db.WarehouseDocumentCartons.Any(carton =>
                               carton.LineId == line.Id && carton.ScannedAt != null))
                       select line.Id).AnyAsync(ct);
    }

    private async Task<bool> CanCancelAsync(SalesOrder order, Held[] held, CancellationToken ct)
    {
        if (held.Length == 0 || !await CanChangeAsync(held.Select(row => row.Allocation.Id).ToArray(), ct)) return false;
        return !await db.ShipmentRecords.AnyAsync(row => row.SalesOrderId == order.Id &&
                (row.IssuedAt != null || row.DispatchedAt != null || row.ReceivedAt != null || row.ReceivedQuantity > 0), ct) &&
            !await db.AllocationRecords.AnyAsync(row => db.SalesOrderLineRecords.Any(line =>
                line.Id == row.SalesOrderLineId && line.SalesOrderId == order.Id) && row.Status == AllocationInventoryStatuses.Issued, ct);
    }

    private async Task<AllocationRecoveryPart[]> ApplyAsync(SalesOrder order, IReadOnlyList<Selected> selected,
        Planned[] planned, Guid actor, CancellationToken ct)
    {
        var result = new List<AllocationRecoveryPart>();
        var runCode = await db.AllocationRunRecords.Where(row => row.SalesOrderId == order.Id)
            .OrderByDescending(row => row.AttemptNumber).Select(row => row.RunCode).FirstAsync(ct);
        foreach (var source in selected)
        {
            var allocation = source.Source.Allocation;
            var template = (Allocation)db.Entry(allocation).CurrentValues.ToObject();
            var oldUnit = template.NetAmount / template.AllocatedQuantity;
            var oldBatchId = source.Source.Hold.BatchId;
            var oldBatch = await db.BatchRecords.SingleAsync(row => row.Id == oldBatchId, ct);
            var previous = await db.InventoryBalanceRecords.SingleAsync(row => row.BatchId == oldBatchId, ct);
            if (previous.ReservedQuantity < source.Quantity || source.Source.Hold.Quantity < source.Quantity)
                throw InventoryLockOperationException.Conflict("Giữ tồn thay đổi; tải lại trước khi phân bổ lại.");
            MoveHold(previous, source.Source.Line.ProductId, allocation.Id, -source.Quantity, actor, runCode);
            var kept = template.AllocatedQuantity - source.Quantity;
            source.Source.Hold.Quantity -= source.Quantity;
            if (kept == 0)
            {
                source.Source.Hold.Status = ReservationStatuses.Released;
                source.Source.Hold.ReleasedAt = clock.GetUtcNow();
                allocation.Status = AllocationInventoryStatuses.Released;
            }
            else
            {
                Scale(allocation, kept, template.BillingPricePartsJson is null
                    ? Math.Min(template.NetAmount, Money(oldUnit * kept))
                    : DeliveryAllocationPricing.KeepPortion(allocation, kept));
                // A previously accepted manual lot offer may have moved only the physical hold.
                allocation.BatchId = oldBatchId;
                allocation.WarehouseId = oldBatch.WarehouseId;
            }
            var sequence = await db.AllocationRecords.Where(row => row.SalesOrderLineId == allocation.SalesOrderLineId)
                .MaxAsync(row => row.AllocationSequence, ct);
            sequence = Math.Max(sequence, db.AllocationRecords.Local.Where(row => row.SalesOrderLineId == allocation.SalesOrderLineId)
                .Select(row => row.AllocationSequence).DefaultIfEmpty(0).Max());
            var replacements = new List<Allocation>();
            var remainingQuantity = kept;
            var previousRunningAmount = kept == 0 ? 0 : allocation.NetAmount;
            foreach (var part in planned.Where(row => row.Source == source))
            {
                var replacement = JsonSerializer.Deserialize<Allocation>(JsonSerializer.Serialize(template))!;
                replacement.Id = Guid.NewGuid(); replacement.BatchId = part.Candidate.Batch.Id;
                replacement.WarehouseId = part.Candidate.Warehouse.Id; replacement.AllocationSequence = ++sequence;
                replacement.Status = AllocationInventoryStatuses.Reserved; replacement.CreatedAt = clock.GetUtcNow();
                replacement.DistanceMeters = part.Decision.DistanceMeters;
                replacement.EstimatedArrivalAt = part.Decision.EstimatedArrivalAt;
                replacement.RemainingLifeHoursAtArrival = decimal.ToInt32(decimal.Truncate(part.Decision.RemainingShelfLifeHours));
                replacement.WeightedScore = part.Decision.WeightedScore;
                replacement.BillingPricePartsJson = part.Price.BillingPricePartsJson;
                replacement.BillingWaveLineId = part.Price.BillingWaveLineId;
                replacement.PostPromotionUnitPrice = part.Price.BaseNetUnitPrice;
                replacement.ShelfLifeDiscountPerUnit = part.Price.ShelfLifeDiscountPerUnit;
                replacement.RemainingShelfLifePercent = part.Price.RemainingPercent;
                replacement.ShelfLifeDiscountTierId = part.Price.TierId;
                replacement.ShelfLifeDiscountType = part.Price.DiscountType;
                replacement.ShelfLifeDiscountValue = part.Price.DiscountValue;
                replacement.ShelfLifeDiscountTableVersion = part.Price.DiscountTableVersion;
                replacement.DiscountSourceType = part.Price.ShelfLifeDiscountPerUnit > 0 ? "ShelfLife" :
                    part.Price.BaseNetUnitPrice < part.Price.ListUnitPrice ? "Campaign" : null;
                replacement.DiscountSourceCode = part.Price.ShelfLifeDiscountPerUnit > 0 ? $"HSD-V{part.Price.DiscountTableVersion}" :
                    template.DiscountSourceType == "ShelfLife" ? null : template.DiscountSourceCode;
                replacement.PricedAt = clock.GetUtcNow();
                remainingQuantity += part.Decision.Quantity;
                var runningAmount = remainingQuantity == template.AllocatedQuantity ? template.NetAmount
                    : template.BillingPricePartsJson is null ? Math.Min(template.NetAmount, Money(oldUnit * remainingQuantity))
                    : DeliveryAllocationPricing.PortionAmount(template, 0, remainingQuantity);
                var previousAmount = runningAmount - previousRunningAmount;
                previousRunningAmount = runningAmount;
                Scale(replacement, part.Decision.Quantity, template.BillingPricePartsJson is null
                    ? Math.Min(previousAmount, part.Price.Amount) : part.Price.Amount);
                var uncapped = part.Price.UncappedAmount ?? part.Price.Amount;
                var companyDifference = Math.Max(0, uncapped - replacement.NetAmount);
                replacement.PricingExplanation = $"Thay lô bị khóa. {part.Price.Explanation} FSCM chịu {companyDifference:0} VND.";
                if (replacement.PricingExplanation.Length > 500) replacement.PricingExplanation = replacement.PricingExplanation[..500];
                db.AllocationRecords.Add(replacement);
                db.ReservationRecords.Add(new Reservation { Id = Guid.NewGuid(), AllocationId = replacement.Id,
                    BatchId = replacement.BatchId, Quantity = replacement.AllocatedQuantity,
                    Status = ReservationStatuses.Active, ReservedAt = clock.GetUtcNow() });
                MoveHold(part.Candidate.Balance, source.Source.Line.ProductId, replacement.Id,
                    replacement.AllocatedQuantity, actor, runCode);
                replacements.Add(replacement);
                result.Add(new(allocation.Id, oldBatchId, oldBatch.BatchCode, replacement.Id, replacement.BatchId,
                    part.Candidate.Batch.BatchCode, source.Source.Line.SkuSnapshot, replacement.AllocatedQuantity,
                    previousAmount, uncapped, replacement.NetAmount, companyDifference)
                {
                    OriginalExpirationDate = oldBatch.ExpirationDate,
                    ReplacementExpirationDate = part.Candidate.Batch.ExpirationDate,
                    OriginalShelfLifeDiscountPerUnit = template.ShelfLifeDiscountPerUnit,
                    ReplacementShelfLifeDiscountPerUnit = part.Price.ShelfLifeDiscountPerUnit
                });
            }
            await UpdatePickingAsync(source.Source, kept, replacements, actor, ct);
        }
        return result.ToArray();
    }

    private static decimal Money(decimal value) => decimal.Round(value, 0, MidpointRounding.AwayFromZero);

    private static void Scale(Allocation allocation, decimal quantity, decimal netAmount)
    {
        allocation.AllocatedQuantity = quantity;
        allocation.GrossAmount = Money(allocation.UnitPrice * quantity);
        allocation.NetAmount = netAmount;
        allocation.DiscountAmount = allocation.GrossAmount - allocation.NetAmount;
        allocation.DiscountPercent = allocation.GrossAmount == 0 ? 0 :
            decimal.Round(allocation.DiscountAmount / allocation.GrossAmount * 100, 2, MidpointRounding.AwayFromZero);
    }

    private void MoveHold(InventoryBalance balance, Guid productId, Guid allocationId, decimal quantity,
        Guid actor, string reference)
    {
        balance.ReservedQuantity += quantity;
        balance.AvailableQuantity = balance.PhysicalQuantity - balance.ReservedQuantity;
        balance.Version++; balance.UpdatedAt = clock.GetUtcNow();
        db.InventoryTransactionRecords.Add(new InventoryTransaction { Id = Guid.NewGuid(), BatchId = balance.BatchId,
            WarehouseId = db.BatchRecords.Local.Single(row => row.Id == balance.BatchId).WarehouseId,
            ProductId = productId, CreatedByUserId = actor, SourceType = InventoryTransactionSourceTypes.Allocation,
            SourceId = allocationId, ReferenceCode = reference,
            TransactionType = quantity > 0 ? InventoryTransactionTypes.OrderReserve : InventoryTransactionTypes.OrderRelease,
            ReservedQuantityDelta = quantity, PhysicalQuantityAfter = balance.PhysicalQuantity,
            ReservedQuantityAfter = balance.ReservedQuantity, AvailableQuantityAfter = balance.AvailableQuantity,
            Note = "Phân bổ lại do khóa lô", OccurredAt = clock.GetUtcNow() });
    }

    private async Task UpdatePickingAsync(Held source, decimal kept, IReadOnlyList<Allocation> replacements,
        Guid actor, CancellationToken ct)
    {
        var item = await db.PickingItemRecords.SingleOrDefaultAsync(row => row.AllocationId == source.Allocation.Id, ct);
        if (item is null) return;
        var list = await db.PickingListRecords.SingleAsync(row => row.Id == item.PickingListId, ct);
        var documentLines = await db.WarehouseDocumentLines.Where(row => row.PickingItemId == item.Id &&
            db.WarehouseDocuments.Any(doc => doc.Id == row.DocumentId && doc.Status != "Cancelled")).ToArrayAsync(ct);
        var lineIds = documentLines.Select(row => row.Id).ToArray();
        await WithdrawOffersAsync(source.Order.Id, lineIds, actor, ct);
        var newItems = new List<(Allocation Allocation, PickingItem Item)>();
        foreach (var allocation in replacements)
        {
            var targetList = list.WarehouseId == allocation.WarehouseId ? list :
                await FindReplacementListAsync(list, allocation.WarehouseId, ct);
            if (targetList is null)
            {
                var part = (await db.PickingListRecords.Where(row => row.PurchaseOrderId == list.PurchaseOrderId && row.ExecutionOrderId == list.ExecutionOrderId &&
                    row.WarehouseId == allocation.WarehouseId).MaxAsync(row => (int?)row.BackorderPart, ct) ?? -1) + 1;
                targetList = new PickingList { Id = Guid.NewGuid(), PickingCode = $"PK-R{Guid.NewGuid():N}"[..20],
                    PurchaseOrderId = list.PurchaseOrderId, ExecutionOrderId = list.ExecutionOrderId, WarehouseId = allocation.WarehouseId,
                    BackorderPart = part,
                    Status = PickingListStatuses.Pending, Version = 1, CreatedAt = clock.GetUtcNow(), UpdatedAt = clock.GetUtcNow() };
                db.PickingListRecords.Add(targetList);
            }
            var newItem = new PickingItem { Id = Guid.NewGuid(), PickingListId = targetList.Id, AllocationId = allocation.Id,
                SourceBatchId = allocation.BatchId, RequestedQuantity = allocation.AllocatedQuantity, Status = PickingItemStatuses.Pending };
            db.PickingItemRecords.Add(newItem);
            newItems.Add((allocation, newItem));
            if (targetList.BackorderPart > 0 && !db.ShipmentRecords.Local.Any(row => row.PickingListId == targetList.Id) &&
                !await db.ShipmentRecords.AnyAsync(row => row.PickingListId == targetList.Id, ct))
                db.ShipmentRecords.Add(new Shipment { Id = Guid.NewGuid(), SalesOrderId = source.Order.Id,
                    WarehouseId = targetList.WarehouseId, PickingListId = targetList.Id, BackorderPart = targetList.BackorderPart,
                    ShipmentCode = await shipmentStore.NextShipmentCodeAsync(ct), Status = ShipmentStatuses.WaitingToPick,
                    Version = 1, CreatedAt = clock.GetUtcNow(), UpdatedAt = clock.GetUtcNow() });
            targetList.Version++; targetList.UpdatedAt = clock.GetUtcNow();
        }
        foreach (var old in documentLines)
        {
            var cartons = await db.WarehouseDocumentCartons.Where(row => row.LineId == old.Id).ToArrayAsync(ct);
            db.WarehouseDocumentCartons.RemoveRange(cartons); // Only unscanned placeholders reach this method.
            foreach (var (allocation, newItem) in newItems.Where(row => row.Allocation.WarehouseId == list.WarehouseId))
            {
                var batch = await db.BatchRecords.SingleAsync(row => row.Id == allocation.BatchId, ct);
                var line = (WarehouseDocumentLine)db.Entry(old).CurrentValues.ToObject();
                line.Id = Guid.NewGuid(); line.PickingItemId = newItem.Id; line.BatchId = batch.Id;
                line.BatchCode = batch.BatchCode; line.ProductionDate = batch.ProductionDate; line.ExpirationDate = batch.ExpirationDate;
                line.SourceLotCode = null; line.Quantity = allocation.AllocatedQuantity;
                db.WarehouseDocumentLines.Add(line);
            }
            if (kept > 0) old.Quantity = kept;
            else db.WarehouseDocumentLines.Remove(old);
            var document = await db.WarehouseDocuments.SingleAsync(row => row.Id == old.DocumentId, ct);
            document.Version++;
        }
        if (kept > 0) item.RequestedQuantity = kept;
        else
        {
            // Historical cancelled documents can keep an allocation reference without retaining an issuable picking row.
            foreach (var historic in await db.WarehouseDocumentLines.Where(row => row.PickingItemId == item.Id &&
                         db.WarehouseDocuments.Any(doc => doc.Id == row.DocumentId && doc.Status == "Cancelled")).ToArrayAsync(ct))
                historic.PickingItemId = null;
            db.PickingItemRecords.Remove(item);
        }
        list.Version++; list.UpdatedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        if (!await db.PickingItemRecords.AnyAsync(row => row.PickingListId == list.Id, ct))
        {
            list.Status = PickingListStatuses.Cancelled;
            foreach (var shipment in await db.ShipmentRecords.Where(row => row.PickingListId == list.Id &&
                         row.Status == ShipmentStatuses.WaitingToPick).ToArrayAsync(ct))
            { shipment.Status = ShipmentStatuses.ClosedUndelivered; shipment.Version++; shipment.UpdatedAt = clock.GetUtcNow(); }
        }
        foreach (var id in documentLines.Select(row => row.DocumentId).Distinct())
            if (!await db.WarehouseDocumentLines.AnyAsync(row => row.DocumentId == id, ct))
                (await db.WarehouseDocuments.SingleAsync(row => row.Id == id, ct)).Status = "Cancelled";
    }

    private async Task<PickingList?> FindReplacementListAsync(PickingList source, Guid warehouseId, CancellationToken ct)
    {
        var stored = await db.PickingListRecords.Where(row => row.PurchaseOrderId == source.PurchaseOrderId && row.ExecutionOrderId == source.ExecutionOrderId &&
            row.WarehouseId == warehouseId && (row.Status == PickingListStatuses.Pending || row.Status == PickingListStatuses.Exception))
            .OrderBy(row => row.BackorderPart).ToArrayAsync(ct);
        var candidates = db.PickingListRecords.Local.Concat(stored).DistinctBy(row => row.Id).Where(row =>
            row.PurchaseOrderId == source.PurchaseOrderId && row.ExecutionOrderId == source.ExecutionOrderId && row.WarehouseId == warehouseId &&
            (row.Status == PickingListStatuses.Pending || row.Status == PickingListStatuses.Exception));
        foreach (var candidate in candidates)
        {
            if (await db.WarehouseDocumentLines.AnyAsync(row => row.PickingListId == candidate.Id &&
                    db.WarehouseDocuments.Any(doc => doc.Id == row.DocumentId && doc.Status != "Cancelled"), ct) ||
                await db.ShipmentRecords.AnyAsync(row => row.PickingListId == candidate.Id &&
                    (row.IssuedAt != null || row.DispatchedAt != null || row.ReceivedAt != null), ct)) continue;
            if (candidate.Status == PickingListStatuses.Exception)
            {
                if (await db.PickingItemRecords.AnyAsync(row => row.PickingListId == candidate.Id, ct)) continue;
                candidate.Status = PickingListStatuses.Pending;
                candidate.StartedAt = null; candidate.ConfirmedAt = null; candidate.ConfirmedByUserId = null;
                candidate.AssignedToUserId = null;
                foreach (var shipment in await db.ShipmentRecords.Where(row => row.PickingListId == candidate.Id &&
                             row.Status == ShipmentStatuses.ClosedUndelivered).ToArrayAsync(ct))
                { shipment.Status = ShipmentStatuses.WaitingToPick; shipment.ExceptionReason = null; shipment.Version++; shipment.UpdatedAt = clock.GetUtcNow(); }
            }
            return candidate;
        }
        return null;
    }

    private async Task WithdrawOffersAsync(Guid orderId, Guid[] lineIds, Guid actor, CancellationToken ct)
    {
        var offers = await db.AuditLogRecords.AsNoTracking().Where(row => row.EntityId == orderId && row.Action == "PickingLotOffered")
            .Select(row => row.NewValues!).ToArrayAsync(ct);
        foreach (var offer in offers.Select(json => JsonSerializer.Deserialize<PickingLotOffer>(json)!).Where(row => lineIds.Contains(row.LineId)))
            db.AuditLogRecords.Add(new AuditLog { Id = Guid.NewGuid(), EntityName = nameof(SalesOrder), EntityId = orderId,
                Action = "PickingLotWithdrawn", NewValues = JsonSerializer.Serialize(new { OfferId = offer.Id, Accepted = false }),
                UserAccountId = actor, Reason = "Đã phân bổ lại do khóa lô", CreatedAt = clock.GetUtcNow() });
    }

    private async Task CancelAsync(SalesOrder order, Held[] held, Guid actor, CancellationToken ct)
    {
        var previousStatus = order.Status;
        foreach (var source in held)
        {
            var batch = await db.BatchRecords.SingleAsync(row => row.Id == source.Hold.BatchId, ct);
            var balance = await db.InventoryBalanceRecords.SingleAsync(row => row.BatchId == batch.Id, ct);
            MoveHold(balance, source.Line.ProductId, source.Allocation.Id, -source.Hold.Quantity, actor, order.OrderCode);
            source.Hold.Status = ReservationStatuses.Released; source.Hold.ReleasedAt = clock.GetUtcNow();
            source.Allocation.Status = AllocationInventoryStatuses.Released;
            await UpdatePickingAsync(source, 0, [], actor, ct);
        }
        order.Status = OrderStatuses.Withdrawn; order.Version++; order.UpdatedAt = clock.GetUtcNow();
        foreach (var po in await db.PurchaseOrderRecords.Where(row => row.SalesOrderId == order.Id).ToArrayAsync(ct))
        { po.Status = "Cancelled"; po.Version++; po.UpdatedAt = clock.GetUtcNow(); }
        foreach (var quote in await db.SalesOrderQuoteRecords.Where(row => row.SalesOrderId == order.Id && row.Status == SalesOrderQuoteStatuses.Issued).ToArrayAsync(ct))
        { quote.Status = SalesOrderQuoteStatuses.Rejected; quote.RejectionReason = "Không đủ lô thay thế"; quote.Version++; quote.UpdatedAt = clock.GetUtcNow(); }
        db.OrderStatusHistoryRecords.Add(new OrderStatusHistory { Id = Guid.NewGuid(), SalesOrderId = order.Id,
            FromStatus = previousStatus, ToStatus = order.Status, ChangedByUserId = actor,
            Reason = "Hủy do không đủ lô thay thế sau khóa tồn", ChangedAt = clock.GetUtcNow() });
    }

    private async Task RevisePendingQuoteAsync(SalesOrder order, decimal reduction, CancellationToken ct)
    {
        var quote = await db.SalesOrderQuoteRecords.Where(row => row.SalesOrderId == order.Id)
            .OrderByDescending(row => row.RevisionNumber).FirstAsync(ct);
        quote.TotalAmount -= reduction; quote.Version++; quote.UpdatedAt = clock.GetUtcNow();
        order.FinalAmount -= reduction; order.DiscountAmount += reduction;
        // There is no accepted invoice yet, so keep the pending line totals aligned with the revised quotation.
        var lines = await db.SalesOrderLineRecords.Where(row => row.SalesOrderId == order.Id).ToArrayAsync(ct);
        foreach (var line in lines)
        {
            line.NetAmount = await db.AllocationRecords.Where(row => row.SalesOrderLineId == line.Id &&
                row.Status != AllocationInventoryStatuses.Released).SumAsync(row => row.NetAmount, ct);
            line.DiscountAmount = line.GrossAmount - line.NetAmount;
        }
    }
}
