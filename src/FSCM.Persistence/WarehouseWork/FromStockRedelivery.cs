using FSCM.Application.Features.Picking;
using FSCM.Application.Features.Shipments;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;
using FSCM.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore;
using FSCM.Persistence.Shipments;

namespace FSCM.Persistence.WarehouseWork;

public sealed record IssueRedeliveryRequest(int ExpectedVersion, string[] QrCodes);

public sealed record RedeliveryIssueCandidate(Guid ShipmentId, string ShipmentCode, string OrderCode,
    string WarehouseCode, decimal OutstandingQuantity, int Version,
    Guid WarehouseId, DateTimeOffset CreatedAt, bool PartiallyDelivered);

public sealed partial class WarehouseWorkService
{
    public async Task<RedeliveryIssueCandidate[]> ListRedeliveryIssuesAsync(Guid actor, string role, CancellationToken ct)
    {
        var query = from root in db.ShipmentRecords.AsNoTracking()
                    join order in db.SalesOrderRecords on root.SalesOrderId equals order.Id
                    join warehouse in db.WarehouseRecords on root.WarehouseId equals warehouse.Id
                    where root.Status == ShipmentStatuses.Exception && root.ReplacementCaseId == null &&
                        root.RetryOfShipmentId == null && warehouse.IsActive &&
                        ReturnReceipts.Where(row => row.ShipmentId == root.Id && row.Status == "Posted" && row.SettlementAt == null &&
                            (row.SourceKind == DeliveryReturn || row.SourceKind == DeliveryLoss)).Sum(row => row.ExpectedQuantity) >=
                            root.TotalQuantity - root.ReceivedQuantity
                    where !db.ShipmentRecords.Any(row => row.RetryOfShipmentId == root.Id &&
                        row.Status != ShipmentStatuses.Received && row.Status != ShipmentStatuses.ClosedUndelivered)
                    select new
                    {
                        root, order.OrderCode, warehouse.Code,
                        EarlierReceived = db.ShipmentRecords.Where(row => row.RetryOfShipmentId == root.Id).Sum(row => row.ReceivedQuantity)
                    };
        if (role != SystemRoles.Admin)
            query = query.Where(row => ReportingScopeQueries.ManagedWarehouses(db, actor).Any(wh => wh.Id == row.root.WarehouseId));
        return await query.Where(row => row.root.TotalQuantity > row.root.ReceivedQuantity + row.EarlierReceived)
            .OrderBy(row => row.root.CreatedAt)
            .Select(row => new RedeliveryIssueCandidate(row.root.Id, row.root.ShipmentCode, row.OrderCode, row.Code,
                row.root.TotalQuantity - row.root.ReceivedQuantity - row.EarlierReceived, row.root.Version,
                row.root.WarehouseId, row.root.CreatedAt, row.root.ReceivedQuantity + row.EarlierReceived > 0)).ToArrayAsync(ct);
    }

    public Task<ShipmentResult> IssueRedeliveryAsync(Guid id, IssueRedeliveryRequest request, Guid actor,
        string role, CancellationToken ct) => Atomic(async () =>
    {
        if (role is not (SystemRoles.Admin or SystemRoles.WarehouseKeeper))
            throw PickingOperationException.Forbidden("Cần quyền xuất kho để xác nhận hàng giao lại.");
        var root = await db.ShipmentRecords.SingleOrDefaultAsync(row => row.Id == id, ct)
            ?? throw PickingOperationException.NotFound("Không tìm thấy phần giao gốc.");
        await Access(root.WarehouseId, actor, role, ct);
        if (root.Status != ShipmentStatuses.Exception || root.Version != request.ExpectedVersion ||
            root.RetryOfShipmentId != null || root.ReplacementCaseId != null ||
            await ReturnReceipts.Where(row => row.ShipmentId == id && row.Status == "Posted" && row.SettlementAt == null &&
                (row.SourceKind == DeliveryReturn || row.SourceKind == DeliveryLoss)).SumAsync(row => row.ExpectedQuantity, ct) <
                root.TotalQuantity - root.ReceivedQuantity)
            throw PickingOperationException.Conflict("Cần chốt hàng về hoặc thất lạc trước khi xuất giao lại.");
        var history = await RedeliveryHistoryAsync(id, ct);
        if (history.Any(IsActiveRedelivery))
            throw PickingOperationException.Conflict("Phần giao lại trước vẫn đang xử lý.");
        var labels = await EligibleIssueLabelsAsync(request.QrCodes, root.WarehouseId, ct);
        var batchIds = labels.Select(label => label.BatchId).Distinct().ToArray();
        var batches = await db.BatchRecords.Where(batch => batchIds.Contains(batch.Id)).ToDictionaryAsync(batch => batch.Id, ct);
        var allocations = await RedeliveryAllocations.ReadAsync(db, root, ct);
        if (allocations.Labels.Where(row => row.Received).Sum(row => row.Allocation.Quantity) != history.Sum(row => row.ReceivedQuantity))
            throw PickingOperationException.Conflict("Thiếu liên kết hàng đã giao với giá phân bổ gốc.");
        var plan = allocations.Plan(labels.Select(label => new RedeliveryLabel(label.Id,
            batches[label.BatchId].ProductId, label.BatchId, label.QrCode, label.Quantity)));
        if (plan.Count != labels.Length)
            throw PickingOperationException.Conflict("Tem quét vượt số lượng chưa giao hoặc sai sản phẩm.");
        var now = clock.GetUtcNow();
        var childId = Guid.NewGuid();
        var part = new Shipment
        {
            Id = childId, ShipmentCode = await BusinessDocumentNumbers.NextCodeAsync(db, "RG", now, ct),
            SalesOrderId = root.SalesOrderId,
            RetryOfShipmentId = id, WarehouseId = root.WarehouseId, Status = ShipmentStatuses.Issued,
            TotalQuantity = labels.Sum(row => row.Quantity), IssuedAt = now, CreatedAt = now, UpdatedAt = now
        };
        await IssueShipmentLabelsAsync(part, labels, actor, now, ct, plan);
        root.Version++;
        root.UpdatedAt = now;
        db.ShipmentRecords.Add(part);
        await db.SaveChangesAsync(ct);
        return await shipments.GetAsync(part.Id, actor, role, ct);
    }, ct);

    private Task<Shipment[]> RedeliveryHistoryAsync(Guid rootId, CancellationToken ct) =>
        db.ShipmentRecords.AsNoTracking().Where(row => row.RetryOfShipmentId == rootId).ToArrayAsync(ct);

    private static bool IsActiveRedelivery(Shipment row) =>
        row.Status is not (ShipmentStatuses.Received or ShipmentStatuses.ClosedUndelivered);

}
