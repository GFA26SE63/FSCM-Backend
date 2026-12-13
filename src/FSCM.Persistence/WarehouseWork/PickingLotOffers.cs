using System.Text.Json;
using FSCM.Application.Features.Inventory;
using FSCM.Application.Features.Orders;
using FSCM.Application.Features.Picking;
using FSCM.Application.Features.Shipments;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace FSCM.Persistence.WarehouseWork;

public sealed record ProposePickingLotRequest(string BatchCode, int ExpectedVersion, decimal? ApprovedCompanyDifference = null);
public sealed record DecidePickingLotRequest(bool Accepted);

public sealed record PickingLotOffer(Guid Id, Guid DocumentId, Guid LineId, Guid OrderId, Guid OriginalBatchId,
    Guid BatchId, string BatchCode, DateOnly ExpirationDate, string Sku, decimal Quantity, decimal LockedAmount,
    int Revision, Guid ShortageId)
{
    public PickingLotPrice? InternalPrice { get; init; }
    public Guid? CompanyDifferenceApprovedBy { get; init; }
}

public sealed partial class WarehouseWorkService
{
    private const string LotOffered = "PickingLotOffered";
    private const string LotDecided = "PickingLotDecided";
    private const string LotWithdrawn = "PickingLotWithdrawn";

    public Task<PickingLotOffer> ProposePickingLotAsync(Guid id, Guid shortageId, ProposePickingLotRequest request,
        Guid actor, string role, CancellationToken ct) => Atomic(async () =>
    {
        if (role is not (SystemRoles.Admin or SystemRoles.Operator))
            throw PickingOperationException.Forbidden("Chỉ điều phối được đề xuất đổi lô.");
        var document = await Find(id, ct);
        await Access(document.WarehouseId, actor, role, ct);
        Version(document, request.ExpectedVersion);
        EnsureOpenOrderPicking(document);
        var source = await LoadProposedLotAsync(document, shortageId, request.BatchCode, ct);
        var price = await PriceReplacementLotAsync(source, ct);
        if (price?.CompanyDifference > 0)
        {
            if (role != SystemRoles.Admin)
                throw PickingOperationException.Forbidden("Cần Admin duyệt khoản công ty bù trước khi gửi đề xuất đổi lô.");
            if (request.ApprovedCompanyDifference != price.CompanyDifference)
                throw PickingOperationException.Conflict("Chênh lệch giá cần được xác nhận theo số tiền mới nhất. Hãy kiểm tra lại giá.");
        }
        var offer = new PickingLotOffer(Guid.NewGuid(), id, source.Line.Id, source.Order.Id, source.Item.SourceBatchId,
            source.Batch.Id, source.Batch.BatchCode, source.Batch.ExpirationDate, source.Line.Sku,
            source.Line.Quantity, source.Allocation.NetAmount, document.Version, shortageId)
        {
            InternalPrice = price,
            CompanyDifferenceApprovedBy = price?.CompanyDifference > 0 ? actor : null
        };
        db.AuditLogRecords.Add(new AuditLog { Id = offer.Id, EntityName = nameof(SalesOrder), EntityId = offer.OrderId,
            Action = LotOffered, Reason = "Đề xuất đổi lô theo báo thiếu", NewValues = JsonSerializer.Serialize(offer),
            UserAccountId = actor, CreatedAt = clock.GetUtcNow() });
        AddPickingShortageEvent(document, actor, ShortageAcknowledged, $"Chờ retailer xác nhận lô {offer.BatchCode}",
            new ShortageAcknowledgment(shortageId, "ProposeAlternateLot", document.Version));
        await db.SaveChangesAsync(ct);
        return offer;
    }, ct);

    public async Task<PickingLotOffer[]> ListPickingLotOffersAsync(Guid orderId, Guid actor, string role, CancellationToken ct)
    {
        await RequireRetailerOrderAsync(orderId, actor, role, ct);
        var offers = await PendingLotOffersAsync(orderId, ct);
        var visible = new List<PickingLotOffer>();
        foreach (var offer in offers)
        {
            if (await (from line in Lines
                       join doc in Documents on line.DocumentId equals doc.Id
                       join item in db.PickingItemRecords on line.PickingItemId equals (Guid?)item.Id
                       where line.Id == offer.LineId && doc.Status == "Open" && item.PickedQuantity == 0 &&
                           item.SourceBatchId == offer.OriginalBatchId
                       select line.Id).AnyAsync(ct))
                visible.Add(offer with { InternalPrice = null, CompanyDifferenceApprovedBy = null });
        }
        return visible.ToArray();
    }

    public Task<bool> DecidePickingLotAsync(Guid orderId, Guid offerId, DecidePickingLotRequest request,
        Guid actor, string role, CancellationToken ct) => Atomic(async () =>
    {
        await RequireRetailerOrderAsync(orderId, actor, role, ct);
        var recorded = await db.AuditLogRecords.AsNoTracking().Where(row =>
            row.EntityName == nameof(SalesOrder) && row.EntityId == orderId && row.Action == LotDecided)
            .Select(row => row.NewValues!).ToArrayAsync(ct);
        var previousDecision = recorded.Select(row => JsonSerializer.Deserialize<LotDecision>(row)!)
            .SingleOrDefault(row => row.OfferId == offerId);
        if (previousDecision is not null)
        {
            if (previousDecision.Accepted == request.Accepted) return request.Accepted;
            throw PickingOperationException.Conflict("Retailer đã gửi quyết định khác cho đề xuất này.");
        }
        var offer = (await PendingLotOffersAsync(orderId, ct)).SingleOrDefault(row => row.Id == offerId)
            ?? throw PickingOperationException.Conflict("Đề xuất đã được xử lý hoặc đã có đề xuất mới.");
        var document = await Find(offer.DocumentId, ct);
        if (request.Accepted)
        {
            EnsureOpenOrderPicking(document);
            var source = await LoadLotSourceAsync(document.Id, offer.LineId, offer.BatchId, ct);
            if (source.Item.SourceBatchId != offer.OriginalBatchId || source.Line.Quantity != offer.Quantity ||
                source.Batch.ExpirationDate != offer.ExpirationDate || source.Allocation.NetAmount != offer.LockedAmount)
                throw PickingOperationException.Conflict("Lô hoặc điều kiện đã thay đổi. Cần gửi lại đề xuất.");
            var price = offer.InternalPrice ?? await PriceReplacementLotAsync(source, ct);
            if (price?.CompanyDifference > 0)
            {
                if (offer.CompanyDifferenceApprovedBy is not { } approver)
                    throw PickingOperationException.Conflict("Đề xuất chưa được duyệt khoản công ty bù. Cần gửi lại đề xuất.");
                await RecordCompanyDifferenceAsync(document, source, offer, price, approver, ct);
            }
            var hold = await db.ReservationRecords.SingleOrDefaultAsync(row =>
                row.AllocationId == source.Allocation.Id && row.Status == ReservationStatuses.Active, ct);
            if (hold is null || hold.BatchId != source.Item.SourceBatchId || hold.Quantity != offer.Quantity)
                throw PickingOperationException.Conflict("Giữ tồn của dòng đơn đã thay đổi.");
            var previous = await db.InventoryBalanceRecords.SingleAsync(row => row.BatchId == hold.BatchId, ct);
            if (previous.ReservedQuantity < offer.Quantity)
                throw PickingOperationException.Conflict("Số giữ của lô gốc không đủ.");
            MoveLotHold(document, previous, source.Line.ProductId, -offer.Quantity, actor);
            MoveLotHold(document, source.Balance, source.Line.ProductId, offer.Quantity, actor);
            hold.BatchId = source.Batch.Id;
            source.Item.SourceBatchId = source.Batch.Id;
            source.Line.BatchId = source.Batch.Id;
            source.Line.BatchCode = source.Batch.BatchCode;
            source.Line.ProductionDate = source.Batch.ProductionDate;
            source.Line.ExpirationDate = source.Batch.ExpirationDate;
            source.Line.SourceLotCode = await db.Set<FactoryProductionBatch>().Where(row => row.Id == source.Batch.FactoryProductionBatchId)
                .Select(row => row.Code).SingleOrDefaultAsync(ct);
        }
        db.AuditLogRecords.Add(new AuditLog { Id = Guid.NewGuid(), EntityName = nameof(SalesOrder), EntityId = orderId,
            Action = LotDecided, Reason = request.Accepted ? "Retailer đồng ý đổi lô" : "Retailer từ chối đổi lô",
            NewValues = JsonSerializer.Serialize(new LotDecision(offerId, request.Accepted)),
            UserAccountId = actor, CreatedAt = clock.GetUtcNow() });
        AddPickingShortageEvent(document, actor, ShortageAcknowledged,
            request.Accepted ? $"Retailer đã đồng ý lô {offer.BatchCode}" : $"Retailer đã từ chối lô {offer.BatchCode}",
            new ShortageAcknowledgment(offer.ShortageId, "ProposeAlternateLot", document.Version));
        await db.SaveChangesAsync(ct);
        return request.Accepted;
    }, ct);

    private sealed record LotDecision(Guid OfferId, bool Accepted);
    private sealed record LotSource(WarehouseDocumentLine Line, PickingItem Item, Allocation Allocation,
        SalesOrder Order, Batch Batch, InventoryBalance Balance);

    private async Task<LotSource> LoadLotSourceAsync(Guid documentId, Guid lineId, Guid batchId, CancellationToken ct)
    {
        var source = await (from line in Lines
                            join doc in Documents on line.DocumentId equals doc.Id
                            join item in db.PickingItemRecords on line.PickingItemId equals (Guid?)item.Id
                            join allocation in db.AllocationRecords on item.AllocationId equals allocation.Id
                            join orderLine in db.SalesOrderLineRecords on allocation.SalesOrderLineId equals orderLine.Id
                            join order in db.SalesOrderRecords on orderLine.SalesOrderId equals order.Id
                            from candidate in db.BatchRecords
                            join balance in db.InventoryBalanceRecords on candidate.Id equals balance.BatchId
                            where line.Id == lineId && doc.Id == documentId && candidate.Id == batchId &&
                                candidate.WarehouseId == doc.WarehouseId && candidate.ProductId == line.ProductId
                            select new LotSource(line, item, allocation, order, candidate, balance)).SingleOrDefaultAsync(ct)
            ?? throw PickingOperationException.NotFound("Không tìm thấy lô cùng kho và sản phẩm.");
        if (source.Order.Status is not (OrderStatuses.ConvertedToPo or OrderStatuses.Picking or OrderStatuses.Delivering))
            throw PickingOperationException.Conflict("Chỉ đổi lô cho PO đang chờ giao.");
        if (source.Item.PickedQuantity != 0 || source.Batch.Id == source.Item.SourceBatchId ||
            source.Balance.AvailableQuantity < source.Line.Quantity ||
            await Cartons.AnyAsync(row => row.LineId == lineId && row.ScannedAt != null, ct) ||
            await db.PickingItemRecords.AnyAsync(row => row.PickingListId == source.Item.PickingListId && row.Id != source.Item.Id &&
                row.SourceBatchId == batchId && db.AllocationRecords.Any(allocation => allocation.Id == row.AllocationId &&
                    allocation.SalesOrderLineId == source.Allocation.SalesOrderLineId), ct))
            throw PickingOperationException.Conflict("Cần dòng chưa quét thùng và lô khác đủ tồn, chưa dùng cho cùng dòng đơn.");
        await ValidBatch(source.Batch, source.Batch.WarehouseId, ct);
        var promises = await FSCM.Persistence.DeliveryWaves.DeliveryInventoryHolds.ReadAsync(db, null, ct,
            clock.GetUtcNow(), includeTentatives: true, excludeOrder: source.Order.Id);
        if (source.Balance.AvailableQuantity - promises.Where(h => h.BatchId == source.Batch.Id).Sum(h => h.Quantity) < source.Line.Quantity)
            throw PickingOperationException.Conflict("Lô thay thế đã giữ cho đơn khác; chọn nguồn tồn tự do.");
        var warehouse = await db.WarehouseRecords.SingleAsync(row => row.Id == source.Batch.WarehouseId, ct);
        var backorderPart = await db.PickingListRecords.Where(row => row.Id == source.Item.PickingListId)
            .Select(row => row.BackorderPart).SingleAsync(ct);
        var guard = deliveryGuard ?? throw new InvalidOperationException("Thiếu bộ kiểm tra điều kiện giao hàng.");
        await guard.ValidateDispatchAsync(new(new Shipment { WarehouseId = warehouse.Id, BackorderPart = backorderPart }, source.Order, warehouse, "",
            [new(source.Allocation.SalesOrderLineId, 0, source.Line.ProductId, source.Line.Sku, source.Line.ProductName,
                batchId, source.Batch.BatchCode, source.Line.Quantity, 0, source.Allocation.NetAmount)]), clock.GetUtcNow(), ct);
        return source;
    }

    private async Task<PickingLotOffer[]> PendingLotOffersAsync(Guid orderId, CancellationToken ct)
    {
        var rows = await db.AuditLogRecords.AsNoTracking().Where(row => row.EntityName == nameof(SalesOrder) &&
            row.EntityId == orderId && (row.Action == LotOffered || row.Action == LotDecided || row.Action == LotWithdrawn)).ToArrayAsync(ct);
        var decisions = rows.Where(row => row.Action != LotOffered)
            .Select(row => JsonSerializer.Deserialize<LotDecision>(row.NewValues!)!.OfferId).ToHashSet();
        return rows.Where(row => row.Action == LotOffered).Select(row => JsonSerializer.Deserialize<PickingLotOffer>(row.NewValues!)!)
            .OrderByDescending(offer => offer.Revision)
            .DistinctBy(offer => offer.LineId).Where(offer => !decisions.Contains(offer.Id)).ToArray();
    }

    private async Task WithdrawLotOfferAsync(Guid lineId, Guid actor, string reason, CancellationToken ct)
    {
        var orderId = await Lines.Where(row => row.Id == lineId).Select(row => row.SalesOrderId).SingleAsync(ct);
        if (orderId is null) return;
        var pending = (await PendingLotOffersAsync(orderId.Value, ct)).SingleOrDefault(row => row.LineId == lineId);
        if (pending is null) return;
        db.AuditLogRecords.Add(new AuditLog { Id = Guid.NewGuid(), EntityName = nameof(SalesOrder), EntityId = orderId.Value,
            Action = LotWithdrawn, Reason = reason, NewValues = JsonSerializer.Serialize(new LotDecision(pending.Id, false)),
            UserAccountId = actor, CreatedAt = clock.GetUtcNow() });
    }

    private async Task RequireRetailerOrderAsync(Guid orderId, Guid actor, string role, CancellationToken ct)
    {
        if (role != SystemRoles.Retailer || !await (from order in db.SalesOrderRecords
            join retailer in db.RetailerRecords on order.RetailerId equals retailer.Id
            where order.Id == orderId && retailer.UserAccountId == actor select order.Id).AnyAsync(ct))
            throw PickingOperationException.Forbidden("Chỉ retailer của đơn được quyết định đề xuất.");
    }

    private void MoveLotHold(WarehouseDocument document, InventoryBalance balance, Guid productId, decimal quantity, Guid actor)
    {
        var now = clock.GetUtcNow();
        balance.ReservedQuantity += quantity;
        balance.AvailableQuantity = balance.PhysicalQuantity - balance.ReservedQuantity;
        balance.Version++;
        balance.UpdatedAt = now;
        db.InventoryTransactionRecords.Add(new InventoryTransaction
        {
            Id = Guid.NewGuid(), BatchId = balance.BatchId, ProductId = productId, WarehouseId = document.WarehouseId,
            CreatedByUserId = actor, TransactionType = quantity > 0 ? InventoryTransactionTypes.OrderReserve : InventoryTransactionTypes.OrderRelease,
            SourceType = nameof(WarehouseDocument), SourceId = document.Id, ReferenceCode = document.Code,
            ReservedQuantityDelta = quantity, ReservedQuantityAfter = balance.ReservedQuantity,
            PhysicalQuantityAfter = balance.PhysicalQuantity, AvailableQuantityAfter = balance.AvailableQuantity, OccurredAt = now
        });
    }
}
