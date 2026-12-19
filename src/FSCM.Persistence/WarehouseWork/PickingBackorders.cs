using System.Text.Json;
using FSCM.Application.Features.Inventory;
using FSCM.Application.Features.DeliveryWaves;
using FSCM.Application.Features.Picking;
using FSCM.Application.Features.Shipments;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;
using FSCM.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore;

namespace FSCM.Persistence.WarehouseWork;

public sealed record SplitPickingBackorderRequest(int ExpectedVersion);

public sealed partial class WarehouseWorkService
{
    private const string ShortageMoved = "PickingShortageMovedToBackorder";

    public Task<Guid[]> SplitPickingBackorderAsync(Guid id, SplitPickingBackorderRequest request,
        Guid actor, string role, CancellationToken ct) => Atomic(async () =>
    {
        RequireBackorderOperator(role);
        var source = await Find(id, ct);
        await Access(source.WarehouseId, actor, role, ct);
        var operation = $"picking-backorder:{id:N}:{request.ExpectedVersion}:";
        var prior = await Documents.Where(row => row.OperationKey.StartsWith(operation))
            .Select(row => row.Id).ToArrayAsync(ct);
        if (prior.Length > 0) return prior;
        Version(source, request.ExpectedVersion);
        EnsureOpenOrderPicking(source);
        var cartons = await Cartons.Where(row => row.DocumentId == id && row.ScannedAt.HasValue).ToArrayAsync(ct);
        var shortageRows = (await ReadPickingShortagesAsync([id], cartons, ct))[id].ToArray();
        var lines = await Lines.Where(row => row.DocumentId == id).ToArrayAsync(ct);
        var scanned = cartons.ToLookup(row => row.LineId);
        var gaps = lines.Where(line => line.Quantity > scanned[line.Id].Count()).ToArray();
        if (gaps.Length == 0 || cartons.Length == 0 || gaps.Any(line => !shortageRows.Any(shortage =>
                shortage.LineId == line.Id && !shortage.IsRecovered &&
                shortage.MissingQuantity - Math.Max(0, scanned[line.Id].Count() - shortage.PickedAtReport)
                    >= line.Quantity - scanned[line.Id].Count())))
            throw PickingOperationException.Conflict("Cần có thùng đã soạn và ghi nhận đủ số thùng thiếu trên phiếu.");

        var now = clock.GetUtcNow();
        var children = new List<Guid>();
        foreach (var group in lines.GroupBy(line => line.PickingListId!.Value)
                     .Where(group => group.Any(line => gaps.Contains(line))))
        {
            var list = await db.PickingListRecords.SingleAsync(row => row.Id == group.Key, ct);
            var shipment = await db.ShipmentRecords.SingleOrDefaultAsync(row => row.PickingListId == list.Id, ct);
            if (list.WarehouseId != source.WarehouseId ||
                shipment is not null && (shipment.Status != ShipmentStatuses.WaitingToPick || shipment.AssignedAt.HasValue))
                throw PickingOperationException.Conflict("Chỉ tách phần giao cùng kho chưa sẵn sàng và chưa phân xe.");
            var orderId = group.Select(row => row.SalesOrderId!.Value).Distinct().Single();
            var part = 1 + (await db.PickingListRecords.Where(row =>
                row.PurchaseOrderId == list.PurchaseOrderId && row.ExecutionOrderId == list.ExecutionOrderId && row.WarehouseId == list.WarehouseId)
                .MaxAsync(row => (int?)row.BackorderPart, ct) ?? 0);
            var child = await New(source.Kind, "Order", source.WarehouseId, operation + list.Id.ToString("N"),
                request, actor, $"Giao bù từ phiếu {source.Code}", ct);
            child.SourceDocumentId = source.Id;
            Documents.Add(child);
            children.Add(child.Id);

            var hasPicked = group.Any(line => scanned[line.Id].Any());
            var backorderList = hasPicked ? new PickingList
            {
                Id = Guid.NewGuid(), PurchaseOrderId = list.PurchaseOrderId, ExecutionOrderId = list.ExecutionOrderId, WarehouseId = list.WarehouseId,
                BackorderPart = part, Status = PickingListStatuses.Pending, Version = 1, CreatedAt = now, UpdatedAt = now
            } : list;
            backorderList.BackorderPart = part;
            if (hasPicked)
            {
                backorderList.PickingCode = await BusinessDocumentNumbers.NextCodeAsync(db, "PSB", now, ct);
                db.PickingListRecords.Add(backorderList);
            }
            var backorderShipment = !hasPicked && shipment is not null ? shipment : new Shipment
            {
                Id = Guid.NewGuid(), SalesOrderId = orderId, WarehouseId = source.WarehouseId,
                PickingListId = backorderList.Id, Status = ShipmentStatuses.WaitingToPick,
                Version = 1, CreatedAt = now, UpdatedAt = now
            };
            backorderShipment.BackorderPart = part;
            backorderShipment.TotalQuantity = 0;
            if (!ReferenceEquals(shipment, backorderShipment))
            {
                backorderShipment.ShipmentCode = await BusinessDocumentNumbers.NextCodeAsync(db, "SHP-BU", now, ct);
                db.ShipmentRecords.Add(backorderShipment);
            }

            foreach (var line in group.Where(line => gaps.Contains(line)))
            {
                var picked = scanned[line.Id].Count();
                var shortage = shortageRows.First(row => row.LineId == line.Id && !row.IsRecovered);
                var item = await db.PickingItemRecords.SingleAsync(row => row.Id == line.PickingItemId, ct);
                if (item.PickedQuantity != picked || item.RequestedQuantity != line.Quantity)
                    throw PickingOperationException.Conflict("Số thùng trên phiếu và dữ liệu soạn không khớp.");
                await WithdrawLotOfferAsync(line.Id, actor, $"Tách phần giao bù theo {child.Code}", ct);
                AddPickingShortageEvent(source, actor, ShortageMoved, child.Code, shortage.Id);
                var remaining = line.Quantity - picked;
                var deferredLine = line;
                if (picked == 0)
                {
                    item.PickingListId = backorderList.Id;
                    line.PickingListId = backorderList.Id;
                    line.DocumentId = child.Id;
                }
                else
                {
                    var deferredItem = await SplitPickingItemAsync(item, backorderList.Id, remaining, now, ct);
                    deferredLine = (WarehouseDocumentLine)db.Entry(line).CurrentValues.ToObject();
                    deferredLine.Id = Guid.NewGuid();
                    deferredLine.DocumentId = child.Id;
                    deferredLine.PickingItemId = deferredItem.Id;
                    deferredLine.PickingListId = backorderList.Id;
                    deferredLine.Quantity = remaining;
                    Lines.Add(deferredLine);
                    line.Quantity = picked;
                }
                AddPickingShortageEvent(child, actor, ShortageReported, shortage.Reason,
                    new ShortageDetails(deferredLine.Id, remaining, 0));
                backorderShipment.TotalQuantity += remaining;
            }
            backorderList.Version++;
            backorderShipment.Version++;
            await db.SaveChangesAsync(ct);
        }
        await PrepareOrderPickingAsync(id, actor, role, ct);
        return children.ToArray();
    }, ct);

    private async Task<PickingItem> SplitPickingItemAsync(PickingItem item, Guid listId, decimal quantity,
        DateTimeOffset now, CancellationToken ct)
    {
        var allocation = await db.AllocationRecords.SingleAsync(row => row.Id == item.AllocationId, ct);
        var hold = await db.ReservationRecords.SingleAsync(row => row.AllocationId == allocation.Id, ct);
        if (hold.Status != ReservationStatuses.Active || hold.BatchId != item.SourceBatchId ||
            hold.Quantity != item.RequestedQuantity || allocation.AllocatedQuantity != item.RequestedQuantity)
            throw PickingOperationException.Conflict("Giữ tồn hoặc phân bổ đã thay đổi.");

        var deferred = (Allocation)db.Entry(allocation).CurrentValues.ToObject();
        deferred.Id = Guid.NewGuid();
        deferred.AllocationSequence = 1 + await db.AllocationRecords
            .Where(row => row.SalesOrderLineId == allocation.SalesOrderLineId).MaxAsync(row => row.AllocationSequence, ct);
        var ratio = quantity / allocation.AllocatedQuantity;
        // Keep all approved amounts exactly conserved across both shipments.
        deferred.GrossAmount = Math.Round(allocation.GrossAmount * ratio, 2, MidpointRounding.AwayFromZero);
        deferred.NetAmount = allocation.BillingPricePartsJson is null
            ? Math.Round(allocation.NetAmount * ratio, 2, MidpointRounding.AwayFromZero)
            : DeliveryAllocationPricing.KeepPortion(deferred, quantity, allocation.AllocatedQuantity - quantity);
        if (allocation.BillingPricePartsJson is not null)
            DeliveryAllocationPricing.KeepPortion(allocation, allocation.AllocatedQuantity - quantity);
        deferred.DiscountAmount = allocation.DiscountAmount == allocation.GrossAmount - allocation.NetAmount
            ? deferred.GrossAmount - deferred.NetAmount
            : Math.Round(allocation.DiscountAmount * ratio, 2, MidpointRounding.AwayFromZero);
        deferred.AllocatedQuantity = quantity;
        allocation.AllocatedQuantity -= quantity;
        allocation.GrossAmount -= deferred.GrossAmount;
        allocation.NetAmount -= deferred.NetAmount;
        allocation.DiscountAmount -= deferred.DiscountAmount;
        db.AllocationRecords.Add(deferred);
        hold.Quantity -= quantity;
        db.ReservationRecords.Add(new Reservation
        {
            Id = Guid.NewGuid(), AllocationId = deferred.Id, BatchId = hold.BatchId,
            Quantity = quantity, Status = ReservationStatuses.Active, ReservedAt = hold.ReservedAt
        });
        item.RequestedQuantity -= quantity;
        item.Status = PickingItemStatuses.Completed;
        item.CompletedAt = now;
        var deferredItem = new PickingItem
        {
            Id = Guid.NewGuid(), PickingListId = listId, AllocationId = deferred.Id,
            SourceBatchId = hold.BatchId, RequestedQuantity = quantity, Status = PickingItemStatuses.Pending
        };
        db.PickingItemRecords.Add(deferredItem);
        // Make the next split of another allocation on this order line see the assigned sequence.
        await db.SaveChangesAsync(ct);
        return deferredItem;
    }

    private static void RequireBackorderOperator(string role)
    {
        if (role is not (SystemRoles.Admin or SystemRoles.Operator))
            throw PickingOperationException.Forbidden("Chỉ điều phối được xử lý phần chờ giao bù.");
    }
}
