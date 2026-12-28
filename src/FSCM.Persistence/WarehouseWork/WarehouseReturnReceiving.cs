using System.Text.Json;
using FSCM.Application.Features.Inventory;
using FSCM.Application.Features.Complaints;
using FSCM.Application.Features.Orders;
using FSCM.Application.Features.Payments;
using FSCM.Application.Features.Refunds;
using FSCM.Application.Features.Picking;
using FSCM.Application.Features.QrLabels;
using FSCM.Application.Features.Shipments;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;
using FSCM.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore;
using FSCM.Persistence.Shipments;

namespace FSCM.Persistence.WarehouseWork;

public sealed record OpenWarehouseReturnRequest(string SourceKind, Guid SourceId);
public sealed record InspectWarehouseReturnRequest(int ExpectedVersion, string QrCode, string Disposition, string? Note, string? Location,
    decimal? Quantity = null, decimal? QuarantineQuantity = null);
public sealed record PostWarehouseReturnRequest(int ExpectedVersion, string? DiscrepancyReason, DateTimeOffset? RetryAt = null);
public sealed record DisposeWarehouseReturnRequest(int ExpectedVersion, string QrCode, string Reason, bool ReleaseToStock = false);
public sealed record CloseUndeliveredReturnRequest(int ExpectedVersion, string Reason);
public sealed record WarehouseReturnCarton(Guid LabelId, Guid BatchId, string QrCode, decimal Quantity,
    string? Disposition = null, string? Note = null, string? Location = null,
    decimal? InspectedQuantity = null, decimal? QuarantineQuantity = null, bool Posted = false, string? SourceQrCode = null);
public sealed record WarehouseReturnResult(Guid Id, string Code, string SourceKind, Guid SourceId, Guid ShipmentId, Guid WarehouseId,
    string Status, decimal ExpectedQuantity, decimal ReceivedQuantity, int Version, DateTimeOffset? PostedAt, WarehouseReturnCarton[] Cartons,
    DateTimeOffset? SettlementAt, decimal DebtOffsetAmount, decimal RefundAmount, Guid? RefundId,
    DateTimeOffset? CollectionRetryAt = null, DateTimeOffset? CreatedAt = null)
{
    public decimal RemainingQuantity => ExpectedQuantity - ReceivedQuantity;
    public string? DiscrepancyReason { get; init; }
    /// <summary>When the first part was posted; <c>PostedAt</c> stays empty until collection ends.</summary>
    public DateTimeOffset? FirstPostedAt { get; init; }
    public WarehouseReturnOrigin? Original { get; init; }
    /// <summary>How an administrator ended a collection that never became complete.</summary>
    public WarehouseReturnClosure? Closure { get; init; }
    public WarehouseReturnSupplementSummary[] Supplements { get; init; } = [];
}

public sealed partial class WarehouseWorkService
{
    private const string DeliveryReturn = "Delivery";
    private const string ClaimReturn = "Claim";
    private const string AcceptedReturn = "Accepted";
    private const string QuarantinedReturn = "Quarantined";
    private const string MissingReturn = "Missing";
    private const string DisposedReturn = "Disposed";
    private const string ReleasedReturn = "Released";
    private DbSet<WarehouseReturnReceipt> ReturnReceipts => db.Set<WarehouseReturnReceipt>();

    public async Task<WarehouseReturnResult[]> ListReturnsAsync(Guid actor, string role, CancellationToken ct)
    {
        var query = ReturnReceipts.AsNoTracking().Where(row => row.SourceKind != DeliveryLoss);
        if (role is not (SystemRoles.Admin or SystemRoles.Operator))
            query = query.Where(row => ReportingScopeQueries.ManagedWarehouses(db, actor).Any(wh => wh.Id == row.WarehouseId));
        return await ReturnViewsAsync(await query.OrderByDescending(row => row.CreatedAt).ToArrayAsync(ct), ct);
    }

    public Task<WarehouseReturnResult> OpenReturnAsync(OpenWarehouseReturnRequest request, Guid actor, string role, CancellationToken ct) => Atomic(async () =>
    {
        var existing = await ReturnReceipts.SingleOrDefaultAsync(row => row.SourceKind == request.SourceKind && row.SourceId == request.SourceId, ct);
        if (existing is not null)
        {
            await Access(existing.WarehouseId, actor, role, ct);
            return await ReturnViewAsync(existing, ct);
        }
        Shipment? shipment;
        WarehouseReturnCarton[] cartons;
        decimal expected;
        if (request.SourceKind == DeliveryReturn)
        {
            shipment = await db.ShipmentRecords.SingleOrDefaultAsync(row => row.Id == request.SourceId, ct);
            if (shipment is null || shipment.Status != ShipmentStatuses.Exception || shipment.DeliveryOutcomeJson is null)
                throw PickingOperationException.Conflict("Phiếu giao chưa có kết quả xác nhận hàng còn trên xe.");
            await Access(shipment.WarehouseId, actor, role, ct);
            using var log = JsonDocument.Parse(shipment.DeliveryOutcomeJson);
            cartons = log.RootElement.GetProperty("Attempts").EnumerateArray().Last().GetProperty("Cartons").EnumerateArray()
                .Where(row => row.GetProperty("Disposition").GetString() == "OnVehicle")
                .Select(row => new WarehouseReturnCarton(row.GetProperty("LabelId").GetGuid(), row.GetProperty("BatchId").GetGuid(),
                    row.GetProperty("QrCode").GetString()!, row.GetProperty("Quantity").GetDecimal())).ToArray();
            expected = cartons.Sum(row => row.Quantity);
            // Coordinate directly with the shipment version so a retry cannot start while a return is being opened.
            shipment.Version++;
            shipment.UpdatedAt = clock.GetUtcNow();
        }
        else if (request.SourceKind == ClaimReturn)
        {
            var source = await (from claim in db.ReceiptDiscrepancyRecords
                join item in db.ReceiptDiscrepancyItemRecords on claim.Id equals item.ReceiptDiscrepancyId
                where claim.Id == request.SourceId
                select new { Claim = claim, Item = item }).SingleOrDefaultAsync(ct);
            if (source is null || source.Claim.Status != "Approved" || source.Claim.PhysicalHandlingCompleted || !source.Item.ShipmentId.HasValue ||
                !await db.ReturnHandlingDocumentRecords.AnyAsync(row => row.ReceiptDiscrepancyId == request.SourceId && row.Status == "Pending", ct))
                throw PickingOperationException.Conflict("Yêu cầu chưa được duyệt để thu hồi hoặc đã xử lý hàng.");
            shipment = await db.ShipmentRecords.SingleAsync(row => row.Id == source.Item.ShipmentId, ct);
            await Access(shipment.WarehouseId, actor, role, ct);
            expected = source.Claim.ApprovedQuantity ?? 0;
            cartons = await (from link in db.ReceiptConfirmationQrLabelRecords
                join label in db.BatchQrLabelRecords on link.BatchQrLabelId equals label.Id
                where link.ReceiptConfirmationId == source.Claim.ReceiptConfirmationId && label.BatchId == source.Item.BatchId &&
                      label.CurrentWarehouseId == shipment.WarehouseId && label.Status == QrLabelStatuses.Delivered
                select new WarehouseReturnCarton(label.Id, label.BatchId, label.QrCode, label.Quantity, null, null, null)).ToArrayAsync(ct);
            if (source.Item.CartonCodes is { Length: > 0 } selectedCodes)
                cartons = cartons.Where(row => selectedCodes.Contains(row.QrCode, StringComparer.Ordinal)).ToArray();
            if (shipment.RetryOfShipmentId is { } rootId)
            {
                var root = await db.ShipmentRecords.AsNoTracking().SingleAsync(row => row.Id == rootId, ct);
                var trace = await RedeliveryAllocations.ReadAsync(db, root, ct);
                var allowed = await trace.ClaimableLabelsAsync(db, shipment.Id, source.Claim.ReceiptConfirmationId, ct);
                var labelIds = await FindReturnLabelIdsAsync(source.Item.BatchQrLabelId, cartons.Select(row => row.LabelId).ToArray(), ct);
                cartons = cartons.Where(row => labelIds.Contains(row.LabelId) && allowed.Any(slice => slice.Label.Id == row.LabelId &&
                    slice.Allocation.AllocationId == source.Item.AllocationId)).ToArray();
            }
            source.Claim.Version++;
        }
        else throw PickingOperationException.Validation("Nguồn hàng về kho không hợp lệ.");
        if (expected <= 0 || cartons.Length == 0)
            throw PickingOperationException.Conflict("Nguồn này không có tem hàng đủ điều kiện nhận về.");
        var now = clock.GetUtcNow();
        var receipt = new WarehouseReturnReceipt
        {
            Id = Guid.NewGuid(), SourceKind = request.SourceKind, SourceId = request.SourceId, ShipmentId = shipment.Id,
            WarehouseId = shipment.WarehouseId, Code = await BusinessDocumentNumbers.NextCodeAsync(db, "PNK-TRA", now, ct),
            ExpectedQuantity = expected,
            CartonsJson = JsonSerializer.Serialize(cartons), CreatedAt = now, CreatedByUserId = actor
        };
        ReturnReceipts.Add(receipt);
        await db.SaveChangesAsync(ct);
        return ReturnResult(receipt);
    }, ct);

    public Task<WarehouseReturnResult> InspectReturnAsync(Guid id, InspectWarehouseReturnRequest request, Guid actor, string role, CancellationToken ct) => Atomic(async () =>
    {
        var receipt = await FindReturnAsync(id, actor, role, ct);
        var cartons = ReadReturnCartons(receipt);
        var code = request.QrCode?.Trim();
        var index = Array.FindIndex(cartons, row => string.Equals(row.QrCode, code, StringComparison.OrdinalIgnoreCase));
        if (index < 0) throw PickingOperationException.Validation("Tem không thuộc phiếu hàng về.");
        await EnsureClaimCartonSelectionAsync(receipt, [cartons[index]], ct);
        var note = request.Note?.Trim();
        var location = request.Location?.Trim();
        if (request.Disposition is not (AcceptedReturn or QuarantinedReturn or MissingReturn) ||
            note?.Length > 500 || location?.Length > 150 ||
            (request.Disposition != AcceptedReturn && string.IsNullOrWhiteSpace(note)) ||
            (request.Disposition == QuarantinedReturn && string.IsNullOrWhiteSpace(location)))
            throw PickingOperationException.Validation("Hàng cách ly cần vị trí và lý do. Hàng thiếu cần lý do.");
        var current = cartons[index];
        var quantity = request.Disposition == MissingReturn ? 0 : request.Quantity ?? current.Quantity;
        var quarantine = request.QuarantineQuantity ?? 0;
        if (receivingReasons is not null)
        {
            var options = await receivingReasons.ReturnOptionsAsync(ct);
            var hasQuarantine = request.Disposition == QuarantinedReturn || quarantine > 0;
            if ((hasQuarantine && (!options.QuarantineReasons.Any(x => x.Label == note) ||
                                  !options.QuarantineLocations.Any(x => x.Label == location))) ||
                (request.Disposition == MissingReturn && !options.DiscrepancyReasons.Any(x => x.Label == note)))
                throw PickingOperationException.Validation("Chọn lý do và vị trí đang dùng trong cấu hình xử lý hàng.");
        }
        if (current.Posted || quantity < 0 || decimal.Truncate(quantity) != quantity || quantity > current.Quantity ||
            (request.Disposition != MissingReturn && quantity == 0) || quarantine < 0 ||
            decimal.Truncate(quarantine) != quarantine || quarantine > quantity ||
            (quarantine > 0 && (request.Disposition != AcceptedReturn || string.IsNullOrWhiteSpace(note) || string.IsNullOrWhiteSpace(location))) ||
            (!IsClaimReturn(receipt) && (quarantine != 0 || quantity != current.Quantity && request.Disposition != MissingReturn)))
            throw PickingOperationException.Validation("Số kiểm thực tế hoặc số cách ly không hợp lệ với tem và phiếu.");
        var target = current with { Disposition = request.Disposition, Note = note, Location = location,
            InspectedQuantity = quantity, QuarantineQuantity = quarantine };
        if (target == cartons[index]) return await ReturnViewAsync(receipt, ct);
        EnsureOpenReturn(receipt, request.ExpectedVersion);
        cartons[index] = target;
        if (CartonsReceived(cartons) > receipt.ExpectedQuantity)
            throw PickingOperationException.Conflict("Số thùng kiểm đếm vượt số dự kiến.");
        receipt.CartonsJson = JsonSerializer.Serialize(cartons);
        receipt.Version++;
        await db.SaveChangesAsync(ct);
        return await ReturnViewAsync(receipt, ct);
    }, ct);

    public Task<WarehouseReturnResult> PostReturnAsync(Guid id, PostWarehouseReturnRequest request, Guid actor, string role, CancellationToken ct) => Atomic(async () =>
    {
        var receipt = await FindReturnAsync(id, actor, role, ct);
        if (receipt.Status is "Posted" or AwaitingSupplement) return await ReturnViewAsync(receipt, ct);
        EnsureOpenReturn(receipt, request.ExpectedVersion);
        var cartons = ReadReturnCartons(receipt);
        var received = CartonsReceived(cartons);
        if (receipt.SourceKind == DeliveryReturn && cartons.Any(row => row.Disposition is null))
            throw PickingOperationException.Conflict("Cần kiểm đếm hoặc khai thiếu từng tem của chuyến giao.");
        if (received < receipt.ExpectedQuantity && string.IsNullOrWhiteSpace(request.DiscrepancyReason))
            throw PickingOperationException.Validation("Cần lý do khi số thùng thực nhận thấp hơn dự kiến.");
        if (request.DiscrepancyReason?.Length > 500)
            throw PickingOperationException.Validation("Lý do chênh lệch tối đa 500 ký tự.");
        if (received < receipt.ExpectedQuantity && receivingReasons is not null &&
            !(await receivingReasons.ReturnOptionsAsync(ct)).DiscrepancyReasons.Any(x => x.Label == request.DiscrepancyReason?.Trim()))
            throw PickingOperationException.Validation("Chọn lý do chênh lệch đang dùng trong cấu hình xử lý hàng.");
        if (request.RetryAt.HasValue && (receipt.SourceKind != ClaimReturn || received >= receipt.ExpectedQuantity ||
            request.RetryAt <= clock.GetUtcNow()))
            throw PickingOperationException.Validation("Lịch thu hồi lại cần ở tương lai và phiếu còn thiếu hàng.");
        if (receipt.SourceKind == ClaimSupplement && received == 0)
            throw PickingOperationException.Validation("Quét ít nhất một thùng trước khi ghi sổ phiếu nhận bổ sung.");
        // Older apps still send a pickup date, which is no longer kept. A short request always waits for the rest or for an administrator.
        var awaiting = receipt.SourceKind == ClaimReturn && received < receipt.ExpectedQuantity;
        var inspected = cartons.Where(row => row.Disposition is not null && !row.Posted).ToArray();
        await EnsureClaimCartonSelectionAsync(receipt, inspected, ct);
        var finalized = cartons.Where(row => row.Posted || row.Disposition is null).ToList();
        var newlyReceived = new List<WarehouseReturnCarton>();
        var ids = inspected.Select(row => row.LabelId).ToArray();
        var labels = await db.BatchQrLabelRecords.Where(row => ids.Contains(row.Id)).ToDictionaryAsync(row => row.Id, ct);
        var sourceStatus = receipt.SourceKind == DeliveryReturn ? QrLabelStatuses.InTransit : QrLabelStatuses.Delivered;
        var sourceOrderCode = IsClaimReturn(receipt) ? await (from part in db.ShipmentRecords
            join order in db.SalesOrderRecords on part.SalesOrderId equals order.Id
            where part.Id == receipt.ShipmentId select order.OrderCode).SingleAsync(ct) : null;
        var now = clock.GetUtcNow();
        foreach (var carton in inspected)
        {
            if (!labels.TryGetValue(carton.LabelId, out var label) || label.Status != sourceStatus || label.BatchId != carton.BatchId ||
                label.CurrentWarehouseId != receipt.WarehouseId || label.Quantity != carton.Quantity)
                throw PickingOperationException.Conflict("Tem đã đổi trạng thái, sai lô hoặc không thuộc kho nhận.");
            if (carton.Disposition == MissingReturn && IsClaimReturn(receipt))
            {
                finalized.Add(awaiting ? carton with { Disposition = null, InspectedQuantity = null } : carton);
                continue;
            }
            if (sourceOrderCode is not null && await db.QrLabelEventRecords
                .Where(row => row.BatchQrLabelId == label.Id && row.EventType == QrLabelEventTypes.RetailerReceived)
                .OrderByDescending(row => row.OccurredAt).Select(row => row.ReferenceCode).FirstOrDefaultAsync(ct) != sourceOrderCode)
                throw PickingOperationException.Conflict("Tem đã được bàn giao theo đơn khác.");
            if (IsClaimReturn(receipt))
            {
                var handled = await ApplyClaimReturnCartonAsync(receipt, carton, label, sourceOrderCode!, actor, now, ct);
                finalized.AddRange(handled);
                newlyReceived.AddRange(handled.Where(row => row.Posted));
                continue;
            }
            finalized.Add(carton with { Posted = true });
            newlyReceived.Add(carton);
            var next = carton.Disposition switch
            {
                AcceptedReturn => QrLabelStatuses.Available,
                QuarantinedReturn => QuarantinedReturn,
                _ => QrLabelStatuses.Missing
            };
            db.QrLabelEventRecords.Add(new QrLabelEvent
            {
                Id = Guid.NewGuid(), BatchQrLabelId = label.Id, WarehouseId = receipt.WarehouseId, PerformedByUserId = actor,
                OperationKey = $"whret:{receipt.Id:N}:{label.Id:N}", EventType = next == QrLabelStatuses.Missing ? QrLabelEventTypes.Missing : QrLabelEventTypes.Received,
                FromStatus = label.Status, ToStatus = next, Quantity = label.Quantity, ReferenceCode = receipt.Code,
                Note = carton.Note, OccurredAt = now
            });
            label.Status = next;
            label.UpdatedAt = now;
            label.Version++;
        }
        foreach (var group in newlyReceived.Where(row => row.Disposition == AcceptedReturn).GroupBy(row => row.BatchId))
        {
            await AddReturnedStockAsync(receipt, group.Key, group.Sum(row => row.Quantity), actor, now, ct, checkProductionRecall: false);
        }
        receipt.ReceivedQuantity = received;
        receipt.CartonsJson = JsonSerializer.Serialize(finalized);
        receipt.Status = awaiting ? AwaitingSupplement : "Posted";
        receipt.CollectionRetryAt = null;
        receipt.PostedAt = awaiting ? null : now;
        receipt.PostedByUserId = awaiting ? null : actor;
        receipt.Version++;
        db.Add(new AuditLog
        {
            Id = Guid.NewGuid(), EntityName = nameof(WarehouseReturnReceipt), EntityId = id, UserAccountId = actor,
            Action = awaiting ? "PartiallyPosted" : "Posted", CreatedAt = now,
            NewValues = JsonSerializer.Serialize(new { receipt.ReceivedQuantity, request.DiscrepancyReason, request.RetryAt })
        });
        if (receipt.SourceKind == ClaimSupplement) await ApplySupplementAsync(receipt, finalized, actor, now, ct);
        await db.SaveChangesAsync(ct);
        return await ReturnViewAsync(receipt, ct);
    }, ct);

    private async Task EnsureClaimCartonSelectionAsync(WarehouseReturnReceipt receipt,
        IEnumerable<WarehouseReturnCarton> cartons, CancellationToken ct)
    {
        if (!IsClaimReturn(receipt)) return;
        var claimId = await ReturnClaimIdAsync(receipt, ct);
        var codes = await db.ReceiptDiscrepancyItemRecords.Where(row => row.ReceiptDiscrepancyId == claimId)
            .Select(row => row.CartonCodes).SingleAsync(ct);
        // Recheck old open receipts too: their saved carton list may predate selection enforcement.
        if (codes is { Length: > 0 } && cartons.Any(row => !codes.Contains(row.QrCode, StringComparer.Ordinal)))
            throw PickingOperationException.Validation("Tem không thuộc danh sách carton của yêu cầu đổi trả.");
    }

    private async Task AddReturnedStockAsync(WarehouseReturnReceipt receipt, Guid batchId, decimal quantity,
        Guid actor, DateTimeOffset now, CancellationToken ct, bool checkProductionRecall = true)
    {
        var batch = await db.BatchRecords.SingleAsync(row => row.Id == batchId, ct);
        await ValidBatch(batch, receipt.WarehouseId, ct, checkProductionRecall);
        var balance = await db.InventoryBalanceRecords.SingleAsync(row => row.BatchId == batch.Id, ct);
        balance.PhysicalQuantity += quantity;
        balance.AvailableQuantity = balance.PhysicalQuantity - balance.ReservedQuantity;
        balance.Version++;
        balance.UpdatedAt = now;
        batch.Quantity = balance.PhysicalQuantity;
        batch.StockStatus = BatchStockStatuses.InStock;
        batch.Version++;
        batch.UpdatedAt = now;
        db.InventoryTransactionRecords.Add(new InventoryTransaction
        {
            Id = Guid.NewGuid(), BatchId = batch.Id, WarehouseId = batch.WarehouseId, ProductId = batch.ProductId,
            CreatedByUserId = actor, TransactionType = InventoryTransactionTypes.CustomerReturnReceipt,
            SourceType = nameof(WarehouseReturnReceipt), SourceId = receipt.Id, ReferenceCode = receipt.Code,
            PhysicalQuantityDelta = quantity, PhysicalQuantityAfter = balance.PhysicalQuantity, ReservedQuantityAfter = balance.ReservedQuantity,
            AvailableQuantityAfter = balance.AvailableQuantity, OccurredAt = now
        });
    }

    public Task<WarehouseReturnResult> DisposeReturnAsync(Guid id, DisposeWarehouseReturnRequest request, Guid actor, string role, CancellationToken ct) => Atomic(async () =>
    {
        if (role != SystemRoles.Admin)
            throw PickingOperationException.Forbidden("Cần quyền quản trị viên để chốt xử lý hàng cách ly.");
        var receipt = await FindReturnAsync(id, actor, role, ct);
        var cartons = ReadReturnCartons(receipt);
        var index = Array.FindIndex(cartons, row => string.Equals(row.QrCode, request.QrCode?.Trim(), StringComparison.OrdinalIgnoreCase));
        if (index < 0 || receipt.Status is not ("Posted" or AwaitingSupplement))
            throw PickingOperationException.Conflict("Tem không thuộc phiếu hàng về đã ghi sổ.");
        var disposition = request.ReleaseToStock ? ReleasedReturn : DisposedReturn;
        if (cartons[index].Disposition == disposition) return await ReturnViewAsync(receipt, ct);
        if (cartons[index].Disposition != QuarantinedReturn || receipt.Version != request.ExpectedVersion ||
            string.IsNullOrWhiteSpace(request.Reason) || request.Reason.Length > 500)
            throw PickingOperationException.Validation("Chọn tem cách ly và ghi kết quả kiểm lại hoặc lý do tiêu hủy, tối đa 500 ký tự.");
        if (request.ReleaseToStock && receivingReasons is not null &&
            !(await receivingReasons.OptionsAsync(ct)).QuarantineReasons.Any(row => row.Enabled && row.Label == request.Reason.Trim()))
            throw PickingOperationException.Validation("Chọn lý do kiểm lại trong danh mục đang dùng.");
        if (!request.ReleaseToStock && inventoryReasons is not null &&
            !(await inventoryReasons.DisposalReasonsAsync(ct)).Contains(request.Reason.Trim()))
            throw PickingOperationException.Validation("Chọn lý do hủy hàng trong danh mục đang dùng.");
        var label = await db.BatchQrLabelRecords.SingleAsync(row => row.Id == cartons[index].LabelId, ct);
        if (label.Status != QuarantinedReturn || label.CurrentWarehouseId != receipt.WarehouseId)
            throw PickingOperationException.Conflict("Tem không còn ở trạng thái cách ly.");
        var now = clock.GetUtcNow();
        if (request.ReleaseToStock)
            await AddReturnedStockAsync(receipt, label.BatchId, label.Quantity, actor, now, ct);
        label.Status = request.ReleaseToStock ? QrLabelStatuses.Available : QrLabelStatuses.Invalidated;
        if (!request.ReleaseToStock) label.InvalidatedAt = now;
        label.UpdatedAt = now;
        label.Version++;
        db.QrLabelEventRecords.Add(new QrLabelEvent
        {
            Id = Guid.NewGuid(), BatchQrLabelId = label.Id, WarehouseId = receipt.WarehouseId, PerformedByUserId = actor,
            OperationKey = $"whdispose:{receipt.Id:N}:{label.Id:N}",
            EventType = request.ReleaseToStock ? QrLabelEventTypes.Received : QrLabelEventTypes.Invalidated,
            FromStatus = QuarantinedReturn, ToStatus = label.Status, Quantity = label.Quantity,
            ReferenceCode = receipt.Code, Note = request.Reason.Trim(), OccurredAt = now
        });
        cartons[index] = cartons[index] with { Disposition = disposition, Note = request.Reason.Trim() };
        receipt.CartonsJson = JsonSerializer.Serialize(cartons);
        receipt.Version++;
        await db.SaveChangesAsync(ct);
        return await ReturnViewAsync(receipt, ct);
    }, ct);

    public Task<WarehouseReturnResult> CloseUndeliveredReturnAsync(Guid id, CloseUndeliveredReturnRequest request, Guid actor,
        string role, PaymentService payments, IPaymentPlanService paymentPlan, RefundService refunds, CancellationToken ct) => Atomic(async () =>
    {
        if (role is not (SystemRoles.Admin or SystemRoles.Operator))
            throw PickingOperationException.Forbidden("Cần quyền điều phối để chốt phần ngừng giao.");
        var receipt = await FindReturnAsync(id, actor, role, ct);
        if (receipt.SettlementAt.HasValue) return ReturnResult(receipt);
        if (receipt.SourceKind is not (DeliveryReturn or DeliveryLoss) || receipt.Status != "Posted" || receipt.Version != request.ExpectedVersion ||
            string.IsNullOrWhiteSpace(request.Reason) || request.Reason.Trim().Length > 350)
            throw PickingOperationException.Conflict("Cần phiếu hàng về đã ghi sổ, phiên bản hiện tại và lý do ngừng giao.");
        var shipment = await db.ShipmentRecords.SingleAsync(row => row.Id == receipt.ShipmentId, ct);
        if (shipment.Status != ShipmentStatuses.Exception || shipment.DeliveryOutcomeJson is null)
            throw PickingOperationException.Conflict("Phần giao đã đổi trạng thái.");
        var documents = await ReturnReceipts.Where(row => row.ShipmentId == shipment.Id &&
            (row.SourceKind == DeliveryReturn || row.SourceKind == DeliveryLoss)).ToArrayAsync(ct);
        if (documents.Where(row => row.Status == "Posted").Sum(row => row.ExpectedQuantity) < shipment.TotalQuantity - shipment.ReceivedQuantity)
            throw PickingOperationException.Conflict("Cần chốt cả hàng về và thất lạc trước khi ngừng giao.");
        var now = clock.GetUtcNow();
        foreach (var document in documents)
        {
            document.SettlementAt = now;
            document.Version++;
        }
        if (shipment.ReplacementCaseId is { } replacementId)
        {
            var replacement = await db.Set<ReplacementCase>().SingleAsync(row => row.Id == replacementId, ct);
            replacement.Status = "Approved";
            replacement.Version++;
            replacement.UpdatedAt = now;
            shipment.Status = ShipmentStatuses.ClosedUndelivered;
            shipment.ExceptionReason = request.Reason.Trim();
            shipment.Version++;
            shipment.UpdatedAt = now;
            await db.SaveChangesAsync(ct);
            return ReturnResult(receipt);
        }
        if (shipment.RetryOfShipmentId is { } rootId)
        {
            var root = await db.ShipmentRecords.SingleAsync(row => row.Id == rootId, ct);
            root.Version++;
            root.UpdatedAt = now;
            shipment.Status = ShipmentStatuses.ClosedUndelivered;
            shipment.ExceptionReason = request.Reason.Trim();
            shipment.Version++;
            shipment.UpdatedAt = now;
            await db.SaveChangesAsync(ct);
            return ReturnResult(receipt);
        }
        var history = await RedeliveryHistoryAsync(shipment.Id, ct);
        if (history.Any(IsActiveRedelivery))
            throw PickingOperationException.Conflict("Cần chốt kết quả chuyến giao lại đang mở trước khi ngừng giao.");
        var snapshot = await shipments.GetAsync(shipment.Id, actor, role, ct);
        if (snapshot.Lines.Count == 0 || snapshot.Lines.Any(line => (line.ReceivedQuantity ?? 0) > line.Quantity))
            throw PickingOperationException.Conflict("Thiếu số lượng và giá gốc cần đối soát.");
        var allocations = await RedeliveryAllocations.ReadAsync(db, shipment, ct);
        var rates = allocations.Rates.ToLookup(row => row.SourceBatchId);
        var accepted = allocations.Labels.Where(row => row.Received).ToLookup(row => row.Allocation.AllocationId);
        if (accepted.Sum(group => group.Sum(row => row.Allocation.Quantity)) != history.Sum(row => row.ReceivedQuantity))
            throw PickingOperationException.Conflict("Thiếu liên kết hàng giao lại với giá gốc để đối soát.");
        var order = await db.SalesOrderRecords.SingleAsync(row => row.Id == shipment.SalesOrderId, ct);
        var orderId = order.Id;
        var siblings = await db.ShipmentRecords.AsNoTracking().Where(row => row.SalesOrderId == orderId && row.Id != shipment.Id && row.ReplacementCaseId == null && row.RetryOfShipmentId == null)
            .ToArrayAsync(ct);
        var expectedWarehouses = await db.PickingListRecords.AsNoTracking().Where(p => db.PurchaseOrderRecords
            .Any(po => po.Id == p.PurchaseOrderId && (p.ExecutionOrderId ?? po.SalesOrderId) == orderId)).Select(p => p.WarehouseId).Distinct().ToArrayAsync(ct);
        shipment.Status = ShipmentStatuses.ClosedUndelivered;
        shipment.ExceptionReason = request.Reason.Trim();
        shipment.Version++;
        shipment.UpdatedAt = now;
        shipment.ReceivedQuantity += history.Sum(row => row.ReceivedQuantity);
        if (order.Status is not (OrderStatuses.Delivered or OrderStatuses.Completed or OrderStatuses.DeliveryRejected) &&
            expectedWarehouses.All(warehouse => warehouse == shipment.WarehouseId || siblings.Any(row => row.WarehouseId == warehouse)) &&
            siblings.All(row => row.Status is ShipmentStatuses.Received or ShipmentStatuses.ClosedUndelivered ||
                                row.Status == ShipmentStatuses.Exception && row.ReceivedAt.HasValue))
        {
            var old = order.Status;
            order.Status = OrderStatuses.AfterAllPartsClosed(shipment.ReceivedQuantity + siblings.Sum(row => row.ReceivedQuantity));
            order.Version++;
            order.UpdatedAt = now;
            // A rejected order has no delivery date, so no payment due date starts.
            if (order.Status == OrderStatuses.Delivered)
                await paymentPlan.CreateForDeliveredOrderAsync(order, actor, now, ct);
            db.OrderStatusHistoryRecords.Add(new OrderStatusHistory
            {
                Id = Guid.NewGuid(), SalesOrderId = orderId, ChangedByUserId = actor, FromStatus = old,
                ToStatus = order.Status, ChangedAt = now, Reason = "Đã chốt kết quả tất cả phần giao."
            });
        }
        if (order.ParentSalesOrderId != null && await db.Set<DeliveryBillingAgreement>()
                .AnyAsync(a => a.SalesOrderId == order.ParentSalesOrderId, ct))
        {
            await db.SaveChangesAsync(ct);
            var result = await Shipments.DeliveryInvoiceWriter.ClosePartAsync(db, order, actor, now, ct);
            receipt.DebtOffsetAmount = result.DebtOffset;
            receipt.RefundAmount = result.Refund;
            receipt.RefundId = result.RefundId;
            await db.SaveChangesAsync(ct);
            return ReturnResult(receipt);
        }
        var amount = 0m;
        foreach (var line in snapshot.Lines.OrderBy(row => row.LineNumber).ThenBy(row => row.BatchId))
        {
            var originallyReceived = line.ReceivedQuantity ?? 0;
            var redelivered = rates[line.BatchId].Where(rate => rate.ProductId == line.ProductId)
                .Sum(rate => accepted[rate.AllocationId].Sum(row => row.Allocation.Quantity));
            var delivered = originallyReceived + redelivered;
            if (delivered < line.Quantity)
                amount += line.NetAmount - Math.Round(delivered * line.UnitPrice, 0, MidpointRounding.AwayFromZero);
        }
        var before = await payments.GetByOrderAsync(shipment.SalesOrderId, actor, role, ct);
        var split = RequestSettlement.Calculate(amount, before.AdjustedAmount, before.ConfirmedAmount, before.RefundedAmount);
        receipt.DebtOffsetAmount = split.DebtOffset;
        receipt.RefundAmount = split.Refund;
        await db.SaveChangesAsync(ct);
        if (amount > 0)
        {
            var current = await payments.GetByOrderAsync(orderId, actor, role, ct);
            await payments.AdjustReceivableAsync(orderId, new(amount, $"{receipt.Code}: {request.Reason.Trim()}", current.Version),
                $"closed-shipment:{id:N}", actor, role, ct, closedUndeliveredShipment: true);
        }
        if (split.Refund > 0)
        {
            var recipient = await db.RetailerRecords.Where(row => row.Id == order.RetailerId).Select(row => row.Name).SingleAsync(ct);
            var refund = await refunds.CreateAsync(new(orderId, split.Refund, recipient, $"Ngừng giao theo {receipt.Code}"),
                $"refund-undelivered:{id:N}", actor, role, ct);
            receipt = await ReturnReceipts.SingleAsync(row => row.Id == id, ct);
            receipt.RefundId = refund.Id;
            await db.SaveChangesAsync(ct);
        }
        return ReturnResult(receipt);
    }, ct);

    private async Task<WarehouseReturnReceipt> FindReturnAsync(Guid id, Guid actor, string role, CancellationToken ct)
    {
        var receipt = await ReturnReceipts.SingleOrDefaultAsync(row => row.Id == id, ct)
            ?? throw PickingOperationException.NotFound("Không tìm thấy phiếu hàng về.");
        await Access(receipt.WarehouseId, actor, role, ct);
        return receipt;
    }

    private static void EnsureOpenReturn(WarehouseReturnReceipt receipt, int version)
    {
        if (receipt.Status is not ("Open" or "Collected") || receipt.Version != version)
            throw PickingOperationException.Conflict("Phiếu đã thay đổi hoặc đã ghi sổ. Hãy tải lại.");
    }

    private static decimal CartonsReceived(IEnumerable<WarehouseReturnCarton> cartons) =>
        cartons.Where(row => row.Disposition is AcceptedReturn or QuarantinedReturn or DisposedReturn or ReleasedReturn).Sum(row => row.InspectedQuantity ?? row.Quantity);
    private static WarehouseReturnCarton[] ReadReturnCartons(WarehouseReturnReceipt receipt) =>
        JsonSerializer.Deserialize<WarehouseReturnCarton[]>(receipt.CartonsJson) ?? [];
    private static WarehouseReturnResult ReturnResult(WarehouseReturnReceipt receipt) =>
        new(receipt.Id, receipt.Code, receipt.SourceKind, receipt.SourceId, receipt.ShipmentId, receipt.WarehouseId,
            receipt.Status, receipt.ExpectedQuantity, receipt.ReceivedQuantity, receipt.Version, receipt.PostedAt, ReadReturnCartons(receipt),
            receipt.SettlementAt, receipt.DebtOffsetAmount, receipt.RefundAmount, receipt.RefundId, receipt.CollectionRetryAt, receipt.CreatedAt);
}
