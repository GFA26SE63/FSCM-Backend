using FSCM.Application.Features.Inventory;
using FSCM.Application.Features.Picking;
using FSCM.Application.Features.QrLabels;
using FSCM.Application.Features.Shipments;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;
using FSCM.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using FSCM.Persistence.Shipments;

namespace FSCM.Persistence.WarehouseWork;

public sealed record IssueReplacementRequest(int ExpectedVersion, string[] QrCodes);
public sealed record SaveReplacementPickingRequest(int ExpectedVersion, string[] QrCodes);
public sealed record ReplacementPickedCarton(string QrCode, decimal Quantity);
public sealed record ReplacementPickingResult(int PickingVersion, ReplacementPickedCarton[] PickedCartons);
public sealed record ReplacementIssueCandidate(Guid ClaimId, string OrderCode, string Sku, decimal OutstandingQuantity,
    int Version, Guid WarehouseId, int PickingVersion, ReplacementPickedCarton[] PickedCartons, DateTimeOffset CreatedAt = default, Guid OrderId = default);

public sealed partial class WarehouseWorkService
{
    public async Task<ReplacementIssueCandidate[]> ListReplacementIssuesAsync(Guid actor, string role, CancellationToken ct)
    {
        var query = from replacement in db.Set<ReplacementCase>().AsNoTracking()
                    join claim in db.ReceiptDiscrepancyRecords on replacement.ReceiptDiscrepancyId equals claim.Id
                    join item in db.ReceiptDiscrepancyItemRecords on claim.Id equals item.ReceiptDiscrepancyId
                    join order in db.SalesOrderRecords on claim.SalesOrderId equals order.Id
                    join batch in db.BatchRecords on item.BatchId equals batch.Id
                    join product in db.ProductRecords on batch.ProductId equals product.Id
                    where replacement.Status == "Approved" && claim.Status == "Approved" && claim.PhysicalHandlingCompleted
                    select new { replacement, claim, order.OrderCode, OrderId = order.Id, product.Sku };
        if (role is not (SystemRoles.Admin or SystemRoles.Operator))
            query = query.Where(row => ReportingScopeQueries.ManagedWarehouses(db, actor).Any(wh => wh.Id == row.replacement.WarehouseId));
        var open = await query.Select(row => new
        {
            row.claim.Id, row.OrderCode, row.OrderId, row.Sku, row.claim.Version, row.replacement.CreatedAt,
            row.replacement.WarehouseId, PickingVersion = row.replacement.Version, row.replacement.PickedCartonsJson,
            Outstanding = (row.claim.ZeroCollectionWaived ? row.claim.ApprovedQuantity ?? 0 : row.claim.HandledQuantity ?? row.claim.ApprovedQuantity ?? 0) - db.ShipmentRecords
                .Where(part => part.ReplacementCaseId == row.replacement.Id).Sum(part => part.ReceivedQuantity)
        }).Where(row => row.Outstanding > 0).OrderBy(row => row.OrderCode).ThenBy(row => row.Id).ToArrayAsync(ct);
        return open.Select(row => new ReplacementIssueCandidate(row.Id, row.OrderCode, row.Sku, row.Outstanding,
            row.Version, row.WarehouseId, row.PickingVersion, ReadReplacementPicking(row.PickedCartonsJson), row.CreatedAt, row.OrderId)).ToArray();
    }

    public Task<ReplacementPickingResult> SaveReplacementPickingAsync(Guid claimId, SaveReplacementPickingRequest request,
        Guid actor, string role, CancellationToken ct) => Atomic(async () =>
    {
        var source = await FindReplacementForPickingAsync(claimId, actor, role, ct);
        if (source.Case.Version != request.ExpectedVersion)
            throw PickingOperationException.Conflict("Phiếu soạn đã thay đổi. Hãy tải lại trước khi quét tiếp.");
        if (request.QrCodes is null)
            throw PickingOperationException.Validation("Cần gửi danh sách tem đã soạn.");

        var cartons = request.QrCodes.Length == 0 ? [] :
            (await ValidateReplacementLabelsAsync(request.QrCodes, source, ct))
                .Select(label => new ReplacementPickedCarton(label.QrCode, label.Quantity))
                .OrderBy(label => label.QrCode, StringComparer.Ordinal).ToArray();
        if (!cartons.SequenceEqual(ReadReplacementPicking(source.Case.PickedCartonsJson)))
        {
            source.Case.PickedCartonsJson = JsonSerializer.Serialize(cartons);
            source.Case.Version++;
            source.Case.UpdatedAt = clock.GetUtcNow();
            await db.SaveChangesAsync(ct);
        }
        return new ReplacementPickingResult(source.Case.Version, cartons);
    }, ct);

    public Task<ShipmentResult> IssueReplacementAsync(Guid claimId, IssueReplacementRequest request, Guid actor, string role, CancellationToken ct) =>
        Atomic(async () =>
        {
            var source = await FindReplacementForPickingAsync(claimId, actor, role, ct);
            if (source.Claim.Version != request.ExpectedVersion)
                throw PickingOperationException.Conflict("Hồ sơ giao bù hoặc đổi hàng đã thay đổi. Hãy tải lại phiếu.");
            var saved = ReadReplacementPicking(source.Case.PickedCartonsJson);
            if (saved.Length == 0 || request.QrCodes is null || request.QrCodes.Length != saved.Length ||
                !saved.Select(carton => carton.QrCode).ToHashSet(StringComparer.OrdinalIgnoreCase)
                    .SetEquals(request.QrCodes.Select(code => code?.Trim() ?? "")))
                throw PickingOperationException.Conflict("Cần lưu đúng danh sách tem đã soạn trước khi xuất.");
            var labels = await ValidateReplacementLabelsAsync(request.QrCodes, source, ct);
            var quantity = labels.Sum(row => row.Quantity);
            if (labels.Any(label => !saved.Any(carton => carton.QrCode == label.QrCode && carton.Quantity == label.Quantity)))
                throw PickingOperationException.Conflict("Số thùng trên tem đã thay đổi. Hãy kiểm tra và lưu lại tem.");
            var now = clock.GetUtcNow();
            var id = Guid.NewGuid();
            var part = new Shipment
            {
                Id = id, ShipmentCode = await BusinessDocumentNumbers.NextCodeAsync(db, "RPL", now, ct),
                SalesOrderId = source.Claim.SalesOrderId, ReplacementCaseId = source.Case.Id,
                WarehouseId = source.Case.WarehouseId, Status = ShipmentStatuses.Issued, TotalQuantity = quantity,
                IssuedAt = now, CreatedAt = now, UpdatedAt = now
            };
            await IssueShipmentLabelsAsync(part, labels, actor, now, ct);
            source.Case.Status = "Preparing";
            source.Case.PickedCartonsJson = "[]";
            source.Case.Version++;
            source.Case.UpdatedAt = now;
            source.Claim.Version++;
            db.ShipmentRecords.Add(part);
            await db.SaveChangesAsync(ct);
            return await shipments.GetAsync(part.Id, actor, role, ct);
        }, ct);

    private sealed record ReplacementPickingSource(ReceiptDiscrepancy Claim, ReplacementCase Case, Guid ProductId, decimal Outstanding);

    private async Task<ReplacementPickingSource> FindReplacementForPickingAsync(Guid claimId, Guid actor, string role, CancellationToken ct)
    {
        var source = await (from claim in db.ReceiptDiscrepancyRecords
                            join replacement in db.Set<ReplacementCase>() on claim.Id equals replacement.ReceiptDiscrepancyId
                            join item in db.ReceiptDiscrepancyItemRecords on claim.Id equals item.ReceiptDiscrepancyId
                            join batch in db.BatchRecords on item.BatchId equals batch.Id
                            where claim.Id == claimId
                            select new { Claim = claim, Case = replacement, batch.ProductId }).SingleOrDefaultAsync(ct)
            ?? throw PickingOperationException.NotFound("Không tìm thấy yêu cầu giao bù hoặc đổi hàng.");
        await Access(source.Case.WarehouseId, actor, role, ct);
        var history = await db.ShipmentRecords.AsNoTracking().Where(row => row.ReplacementCaseId == source.Case.Id).ToArrayAsync(ct);
        if (source.Claim.Status != "Approved" || !source.Claim.PhysicalHandlingCompleted || source.Case.Status != "Approved" ||
            history.Any(row => row.Status is not (ShipmentStatuses.Received or ShipmentStatuses.ClosedUndelivered)))
            throw PickingOperationException.Conflict("Cần duyệt giao bù/đổi và hoàn tất xử lý hàng cũ trước khi soạn hoặc xuất.");
        var target = source.Claim.ZeroCollectionWaived ? source.Claim.ApprovedQuantity ?? 0
            : source.Claim.HandledQuantity ?? source.Claim.ApprovedQuantity ?? 0;
        return new(source.Claim, source.Case, source.ProductId, target - history.Sum(row => row.ReceivedQuantity));
    }

    private async Task<BatchQrLabel[]> ValidateReplacementLabelsAsync(string[] codes, ReplacementPickingSource source, CancellationToken ct)
    {
        var labels = await EligibleIssueLabelsAsync(codes, source.Case.WarehouseId, ct);
        if (source.Outstanding <= 0 || labels.Sum(row => row.Quantity) > source.Outstanding)
            throw PickingOperationException.Conflict("Số thùng quét vượt phần cần giao bù hoặc đổi.");
        var batchIds = labels.Select(row => row.BatchId).Distinct().ToArray();
        if (await db.BatchRecords.AnyAsync(batch => batchIds.Contains(batch.Id) && batch.ProductId != source.ProductId, ct))
            throw PickingOperationException.Conflict("Tem hàng đổi không khớp sản phẩm gốc.");
        return labels;
    }

    private static ReplacementPickedCarton[] ReadReplacementPicking(string json) =>
        JsonSerializer.Deserialize<ReplacementPickedCarton[]>(json) ?? [];

    private async Task<BatchQrLabel[]> EligibleIssueLabelsAsync(string[]? qrCodes, Guid warehouseId, CancellationToken ct)
    {
        var codes = qrCodes?.Select(code => code?.Trim().ToUpperInvariant() ?? "").ToArray() ?? [];
        if (codes.Length == 0 || codes.Any(string.IsNullOrWhiteSpace) || codes.Distinct().Count() != codes.Length)
            throw PickingOperationException.Validation("Cần quét các tem khác nhau.");
        var labels = await db.BatchQrLabelRecords.Where(row => codes.Contains(row.QrCode)).ToArrayAsync(ct);
        if (labels.Length != codes.Length ||
            labels.Any(row => row.CurrentWarehouseId != warehouseId || row.Status != QrLabelStatuses.Available))
            throw PickingOperationException.Conflict("Tem phải đúng kho và còn khả dụng.");
        return labels;
    }

    private async Task IssueShipmentLabelsAsync(Shipment part, BatchQrLabel[] labels, Guid actor, DateTimeOffset now, CancellationToken ct,
        IReadOnlyDictionary<Guid, RedeliveryAllocation[]>? redelivery = null)
    {
        if (deliveryGuard is not null)
        {
            var order = await db.SalesOrderRecords.AsNoTracking().SingleAsync(row => row.Id == part.SalesOrderId, ct);
            var warehouse = await db.WarehouseRecords.AsNoTracking().SingleAsync(row => row.Id == part.WarehouseId, ct);
            var batchIds = labels.Select(label => label.BatchId).ToArray();
            var sources = await (from batch in db.BatchRecords.AsNoTracking()
                join line in db.SalesOrderLineRecords.AsNoTracking() on batch.ProductId equals line.ProductId
                where batchIds.Contains(batch.Id) && line.SalesOrderId == order.Id
                select new { Batch = batch, Line = line }).ToDictionaryAsync(row => row.Batch.Id, ct);
            var shipmentLines = labels.GroupBy(label => label.BatchId).Select(group =>
            {
                var source = sources[group.Key];
                return new ShipmentLineView(source.Line.Id, source.Line.LineNumber, source.Line.ProductId, source.Line.SkuSnapshot,
                    source.Line.ProductNameSnapshot, group.Key, source.Batch.BatchCode, group.Sum(label => label.Quantity), 0m, 0m);
            }).ToArray();
            await deliveryGuard.ValidateDispatchAsync(new(part, order, warehouse, "", shipmentLines), now, ct);
        }
        var promises = await FSCM.Persistence.DeliveryWaves.DeliveryInventoryHolds.ReadAsync(db, null, ct,
            now, includeTentatives: true, excludeOrder: part.SalesOrderId);
        foreach (var group in labels.GroupBy(row => row.BatchId))
        {
            var batch = await db.BatchRecords.SingleAsync(row => row.Id == group.Key, ct);
            await ValidBatch(batch, part.WarehouseId, ct);
            var balance = await db.InventoryBalanceRecords.SingleAsync(row => row.BatchId == batch.Id, ct);
            var delta = group.Sum(row => row.Quantity);
            if (balance.AvailableQuantity - promises.Where(h => h.BatchId == batch.Id).Sum(h => h.Quantity) < delta)
                throw PickingOperationException.Conflict("Tồn khả dụng không đủ để xuất các tem đã quét.");
            balance.PhysicalQuantity -= delta;
            balance.AvailableQuantity -= delta;
            balance.Version++;
            balance.UpdatedAt = now;
            batch.Quantity = balance.PhysicalQuantity;
            batch.StockStatus = batch.Quantity == 0 ? BatchStockStatuses.Depleted : BatchStockStatuses.InStock;
            batch.Version++;
            batch.UpdatedAt = now;
            db.InventoryTransactionRecords.Add(new InventoryTransaction
            {
                Id = Guid.NewGuid(), BatchId = batch.Id, WarehouseId = batch.WarehouseId, ProductId = batch.ProductId,
                TransactionType = part.ReplacementCaseId.HasValue ? InventoryTransactionTypes.ReplacementIssue : InventoryTransactionTypes.SalesIssue,
                SourceType = part.ReplacementCaseId.HasValue ? nameof(ReplacementCase) : nameof(Shipment), SourceId = part.ReplacementCaseId ?? part.Id,
                ReferenceCode = part.ShipmentCode, CreatedByUserId = actor, PhysicalQuantityDelta = -delta,
                PhysicalQuantityAfter = balance.PhysicalQuantity, ReservedQuantityAfter = balance.ReservedQuantity,
                AvailableQuantityAfter = balance.AvailableQuantity, OccurredAt = now
            });
            foreach (var label in group)
            {
                db.QrLabelEventRecords.Add(new QrLabelEvent
                {
                    Id = Guid.NewGuid(), BatchQrLabelId = label.Id, WarehouseId = part.WarehouseId, PerformedByUserId = actor,
                    OperationKey = $"shipment-issue:{part.Id:N}:{label.Id:N}", EventType = QrLabelEventTypes.Issued,
                    FromStatus = label.Status, ToStatus = QrLabelStatuses.Picked, Quantity = label.Quantity,
                    ReferenceCode = part.ShipmentCode, OccurredAt = now,
                    RedeliveryTraceJson = redelivery is null ? null : JsonSerializer.Serialize(new RedeliveryIssueTrace(batch.Id, redelivery[label.Id]))
                });
                label.Status = QrLabelStatuses.Picked;
                label.CurrentPalletId = null;
                label.Version++;
                label.UpdatedAt = now;
            }
        }
    }
}
