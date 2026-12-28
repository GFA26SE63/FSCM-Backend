using FSCM.Application.Features.Complaints;
using FSCM.Application.Features.Orders;
using FSCM.Application.Features.Payments;
using FSCM.Application.Features.QrLabels;
using FSCM.Application.Features.WarehouseConfiguration;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;
using FSCM.Persistence.DbContexts;
using FSCM.Persistence.WarehouseWork;
using Microsoft.EntityFrameworkCore;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FSCM.Application.Features.Deliveries;

namespace FSCM.Persistence.Complaints;

public sealed partial class ComplaintStore(AppDbContext db) : IComplaintStore
{
    // Read the optional carton column by name from the row JSON during rollout.
    // PostgreSQL then returns an empty array on both legacy rows and pre-migration schemas.
    private IQueryable<ReceiptDiscrepancyItem> ReadItems() =>
        db.ReceiptDiscrepancyItemRecords.FromSqlRaw("""
            SELECT item."Id", item."ReceiptDiscrepancyId", item."BatchId", item."ShipmentId",
                   (to_jsonb(item) ->> 'BatchQrLabelId')::uuid AS "BatchQrLabelId",
                   item."AllocationPlanPriceId", item."AllocationId", item."IssueType",
                   item."ExpectedQuantity", item."ActualReceivedQuantity", item."FinalUnitPrice",
                   item."AdjustmentAmount", item."EvidenceBlobUrl", item."Note",
                   ARRAY(SELECT jsonb_array_elements_text(NULLIF(to_jsonb(item) -> 'CartonCodes', 'null'::jsonb))) AS "CartonCodes"
            FROM "RECEIPT_DISCREPANCY_ITEM" AS item
            """).AsNoTracking();

    public async Task<IReadOnlyCollection<ComplaintTarget>> ListTargetsAsync(Guid actor, Guid orderId, DateTimeOffset now, CancellationToken ct)
    {
        var owned = await (from o in db.SalesOrderRecords join r in db.RetailerRecords on o.RetailerId equals r.Id
            where o.Id == orderId && r.UserAccountId == actor select o.Id).AnyAsync(ct);
        if (!owned) throw ComplaintOperationException.NotFound("Không tìm thấy đơn của cửa hàng.");
        if (await IsPaidCreditAsync(orderId, ct)) return [];
        var deliveryBilling = await IsDeliveryBillingAsync(orderId, ct);
        var billed = deliveryBilling ? await BilledLots(orderId).ToDictionaryAsync(l => (l.ShipmentId, l.BatchId), ct) : null;
        if (billed is { Count: 0 }) return [];
        var windowDays = await ClaimWindowDaysAsync(ct);
        var rows = await (from receipt in db.ReceiptConfirmationRecords
            join part in db.ShipmentRecords on receipt.ShipmentId equals part.Id
            join item in db.ReceiptConfirmationItemRecords on receipt.Id equals item.ReceiptConfirmationId
            join line in db.SalesOrderLineRecords on item.SalesOrderLineId equals line.Id
            join product in db.ProductRecords on line.ProductId equals product.Id
            join batch in db.BatchRecords on item.BatchId equals batch.Id
            join pick in db.PickingItemRecords on part.PickingListId equals pick.PickingListId
            join allocation in db.AllocationRecords on pick.AllocationId equals allocation.Id
            join fallback in db.BatchQrLabelRecords on item.BatchQrLabelId equals fallback.Id
            let scanned = (from link in db.ReceiptConfirmationQrLabelRecords
                join label in db.BatchQrLabelRecords on link.BatchQrLabelId equals label.Id
                where link.ReceiptConfirmationId == receipt.Id && label.BatchId == item.BatchId && label.Status != "Split"
                orderby label.Status == "Delivered" descending, label.QrCode select label.QrCode).FirstOrDefault()
            where receipt.SalesOrderId == orderId && receipt.ShipmentId != null
                && (receipt.Status == ReceiptConfirmationStatuses.Confirmed || receipt.Status == ReceiptConfirmationStatuses.Exception)
                && allocation.SalesOrderLineId == line.Id && pick.SourceBatchId == item.BatchId
                && (scanned != null || (item.ReceivedQuantity == 0 && item.MissingQuantity > 0))
            select new { ReceiptId = receipt.Id, Target = new ComplaintTarget(part.Id, part.ShipmentCode, allocation.Id, product.Sku,
                product.Name, batch.BatchCode, scanned ?? fallback.QrCode, item.ExpectedQuantity,
                item.ReceivedQuantity + item.DamagedQuantity, 0, 0, receipt.ConfirmedAt), item.BatchId, allocation.AllocatedQuantity }).ToArrayAsync(ct);
        var receiptIds = rows.Select(row => row.ReceiptId).Distinct().ToArray();
        var podCartons = (await (from item in ReadItems()
            join claim in db.ReceiptDiscrepancyRecords on item.ReceiptDiscrepancyId equals claim.Id
            where receiptIds.Contains(claim.ReceiptConfirmationId) && db.AuditLogRecords.Any(a =>
                a.EntityName == nameof(ReceiptDiscrepancy) && a.EntityId == claim.Id && a.Action == PodClaimOrigin.AuditAction)
            select item.CartonCodes).ToArrayAsync(ct)).SelectMany(codes => codes ?? []).ToHashSet(StringComparer.Ordinal);
        var scannedLabels = (await (from link in db.ReceiptConfirmationQrLabelRecords
            join label in db.BatchQrLabelRecords on link.BatchQrLabelId equals label.Id
            where receiptIds.Contains(link.ReceiptConfirmationId) && label.Status != "Split"
            select new { link.ReceiptConfirmationId, label.BatchId, label.QrCode, label.Quantity }).ToArrayAsync(ct))
            .Where(row => !podCartons.Contains(row.QrCode)).ToLookup(row => (row.ReceiptConfirmationId, row.BatchId));
        var cutoff = now.AddDays(-windowDays);
        var targets = rows.Where(row => row.Target.ClaimDeadline >= cutoff)
            .Select(row =>
            {
                var labels = scannedLabels[(row.ReceiptId, row.BatchId)];
                return new ClaimTarget(row.Target with
                {
                    CartonCodes = labels.Where(label => label.Quantity == 1).Select(label => label.QrCode).Order().ToArray(),
                    AllowsManualQuantity = !labels.Any(label => label.Quantity == 1) && labels.Any(label => label.Quantity > 1)
                }, row.BatchId, row.AllocatedQuantity);
            })
            .Concat(await RedeliveryTargetsAsync(orderId, null, cutoff, ct))
            .GroupBy(row => (row.Target.ShipmentId, row.Target.AllocationId, row.BatchId, row.LabelId))
            .Select(group => group.OrderBy(row => row.Target.LabelCode).First()).ToArray();
        var allocationIds = targets.Select(row => row.Target.AllocationId).Distinct().ToArray();
        var prior = (await ClaimBudgets().Where(row => row.AllocationId.HasValue && allocationIds.Contains(row.AllocationId.Value))
            .ToArrayAsync(ct)).ToLookup(row => row.AllocationId);
        return targets.Select(row =>
        {
            var target = row.Target;
            if (billed != null)
            {
                var lot = billed.GetValueOrDefault((target.ShipmentId, row.BatchId));
                var accepted = Math.Min(target.ExpectedQuantity, lot?.Quantity ?? 0);
                target = target with { ExpectedQuantity = accepted, ReceivedQuantity = accepted };
            }
            var claims = prior[target.AllocationId];
            var local = claims.Where(claim => claim.ShipmentId == target.ShipmentId && claim.BatchId == row.BatchId && (!row.LabelId.HasValue || claim.LabelId == row.LabelId)).ToArray();
            var remaining = Math.Max(0, Math.Min(target.ExpectedQuantity - local.Sum(claim => claim.Quantity),
                row.AllocationQuantity - claims.Sum(claim => claim.Quantity)));
            return target with
            {
                ClaimDeadline = target.ClaimDeadline!.Value.AddDays(windowDays),
                CartonCodes = target.CartonCodes.Except(claims.SelectMany(claim => claim.CartonCodes ?? [])).ToArray(),
                RemainingClaimableQuantity = remaining,
                RemainingReturnableQuantity = Math.Max(0, Math.Min(remaining,
                    target.ReceivedQuantity - local.Where(claim => claim.RequestType != "Complaint" || claim.RequiresCollection).Sum(claim => claim.Quantity)))
            };
        }).Where(row => row.RemainingClaimableQuantity > 0).ToArray();
    }

    public async Task ExecuteInTransactionAsync(Func<CancellationToken, Task> operation, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is not null) { await operation(ct); return; }
        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            // Serializes complaint decisions and budgets, including the financial side effects.
            await LockComplaintStateAsync(db, ct);
            await operation(ct);
            await tx.CommitAsync(ct);
        });
    }

    internal static Task LockComplaintStateAsync(AppDbContext db, CancellationToken ct) =>
        db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(61811420261110)", ct);

    private Task<bool> IsDeliveryBillingAsync(Guid orderId, CancellationToken ct) =>
        (from o in db.SalesOrderRecords join a in db.Set<DeliveryBillingAgreement>()
            on o.ParentSalesOrderId equals a.SalesOrderId where o.Id == orderId select o.Id).AnyAsync(ct);

    // Only accepted cartons are on the invoice. Excluded POD shortages and damage must
    // not be credited again. Split ceilings are apportioned over the actual shipment lot.
    private sealed record BilledLot(Guid ShipmentId, Guid BatchId, decimal Quantity, decimal Amount)
    {
        public decimal UnitPrice => Amount / Quantity;
    }

    private IQueryable<BilledLot> BilledLots(Guid orderId) =>
        from i in db.Set<DeliveryInvoice>()
        join line in db.Set<DeliveryInvoiceLine>() on i.Id equals line.InvoiceId
        where i.ExecutionOrderId == orderId
        group line by new { line.ShipmentId, line.BatchId } into batch
        select new BilledLot(batch.Key.ShipmentId, batch.Key.BatchId, batch.Sum(l => l.Quantity), batch.Sum(l => l.Amount));

    private async Task<decimal> InvoiceAdjustmentAsync(BilledLot lot, decimal quantity, Guid? excludeId, CancellationToken ct)
    {
        var prior = await ClaimBudgets(excludeId).Where(x => x.ShipmentId == lot.ShipmentId && x.BatchId == lot.BatchId)
            .ToArrayAsync(ct);
        if (prior.Sum(x => x.Quantity) + quantity > lot.Quantity)
            throw ComplaintOperationException.Conflict("Số lượng yêu cầu vượt phần hàng đã tính tiền của lô.");
        // Apply any rounding remainder to the last eligible carton without exceeding the invoice.
        var available = lot.Amount - prior.Sum(x => x.AdjustmentAmount);
        var amount = prior.All(x => x.AdjustmentAmount > 0) && prior.Sum(x => x.Quantity) + quantity == lot.Quantity
            ? available : Money(quantity * lot.UnitPrice);
        return Math.Max(0, Math.Min(available, amount));
    }

    private Task<bool> IsPaidCreditAsync(Guid orderId, CancellationToken ct) =>
        db.PaymentRecords.AnyAsync(payment => payment.SalesOrderId == orderId &&
            payment.Method == OrderPaymentMethods.Credit && payment.Status == PaymentStatuses.Paid, ct);

    public async Task<ReceiptDiscrepancy> CreateAsync(Guid actor, CreateComplaintData data, DateTimeOffset now, CancellationToken ct)
    {
        ReceiptDiscrepancy? result = null;
        await ExecuteInTransactionAsync(async token => result = await CreateCoreAsync(actor, data, now, token), ct);
        return result!;
    }

    private async Task<ReceiptDiscrepancy> CreateCoreAsync(Guid actor, CreateComplaintData data, DateTimeOffset now, CancellationToken ct)
    {
        if (data.RequestType is not ("Complaint" or "Return" or "DamagedCollection"))
            throw ComplaintOperationException.Validation("Loại yêu cầu hoặc phương án bồi hoàn không hợp lệ.");
        if (data.Note?.Length > 2000) throw ComplaintOperationException.Validation("Mô tả tối đa 2000 ký tự.");
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(data with { RequestId = null }))));
        if (data.RequestId.HasValue)
        {
            var priorRequest = await db.ReceiptDiscrepancyRecords.SingleOrDefaultAsync(d => d.ReportedByRetailerUserId == actor && d.RequestId == data.RequestId, ct);
            if (priorRequest is not null)
            {
                if (priorRequest.RequestHash != hash) throw ComplaintOperationException.Conflict("Mã yêu cầu đã dùng với nội dung khác.");
                return priorRequest;
            }
        }
        if (string.IsNullOrWhiteSpace(data.OrderCode) || string.IsNullOrWhiteSpace(data.Sku) || string.IsNullOrWhiteSpace(data.LabelCode))
            throw ComplaintOperationException.Validation("Order, SKU and label are required.");
        if (data.ActualQuantity < 0) throw ComplaintOperationException.Validation("Actual quantity cannot be negative.");
        if (data.RequestType != "Complaint" && string.IsNullOrWhiteSpace(data.Note))
            throw ComplaintOperationException.Validation("Vui lòng ghi rõ lý do trả/thu hồi hàng.");
        var retailer = await db.RetailerRecords.SingleOrDefaultAsync(x => x.UserAccountId == actor && x.Status == "Active", ct)
            ?? throw ComplaintOperationException.Forbidden("The account is not linked to an active retailer.");
        var order = await db.SalesOrderRecords.SingleOrDefaultAsync(x => x.OrderCode == data.OrderCode && x.RetailerId == retailer.Id, ct)
            ?? throw ComplaintOperationException.NotFound("The delivered order was not found for this retailer.");
        if (await IsPaidCreditAsync(order.Id, ct))
            throw ComplaintOperationException.Conflict("Đơn công nợ đã thanh toán đủ và đã đóng quyền gửi khiếu nại.");
        if (data.SettlementMethod != RequiredSettlement(order.PaymentMethod))
            throw ComplaintOperationException.Validation("Phương án bồi hoàn không đúng với phương thức thanh toán của đơn.");
        var (reason, handling) = (await ReadReasonsAsync(ct)).Select(data);
        var issueType = reason.IssueType;
        var line = await (from l in db.SalesOrderLineRecords join p in db.ProductRecords on l.ProductId equals p.Id
                          where l.SalesOrderId == order.Id && p.Sku == data.Sku select new { Line = l, Product = p }).SingleOrDefaultAsync(ct)
            ?? throw ComplaintOperationException.NotFound("The SKU was not found in this order.");
        var label = await (from l in db.BatchQrLabelRecords join b in db.BatchRecords on l.BatchId equals b.Id
                           where l.QrCode == data.LabelCode && b.ProductId == line.Product.Id select new { Label = l, Batch = b }).SingleOrDefaultAsync(ct)
            ?? throw ComplaintOperationException.NotFound("The label does not belong to this order SKU.");
        if (issueType != "Shortage" && (label.Label.Status != QrLabelStatuses.Delivered ||
            data.CartonCodes is null && label.Label.Quantity <= 1))
            throw ComplaintOperationException.Validation("Hàng có tem riêng từng carton phải gửi danh sách QR đã nhận; chỉ tem gộp cũ được nhập số lượng.");
        // A multi-warehouse order has one receipt per shipment part, and a part received with a
        // shortage or damage is itself an Exception receipt - exactly the case a claim exists for.
        // The receipt line is therefore found by order line + batch (+ shipment when given).
        var receiptRows = await (from item in db.ReceiptConfirmationItemRecords
                                 join r in db.ReceiptConfirmationRecords on item.ReceiptConfirmationId equals r.Id
                                 where r.SalesOrderId == order.Id
                                       && (r.Status == ReceiptConfirmationStatuses.Confirmed || r.Status == ReceiptConfirmationStatuses.Exception)
                                       && item.SalesOrderLineId == line.Line.Id && item.BatchId == label.Batch.Id
                                       && (!data.ShipmentId.HasValue || r.ShipmentId == data.ShipmentId.Value)
                                 select new { Receipt = r, Item = item }).ToArrayAsync(ct);
        if (receiptRows.Length == 0)
            throw ComplaintOperationException.Conflict("The batch was not recorded on a confirmed shipment receipt of this order.");
        if (receiptRows.Length > 1)
            throw ComplaintOperationException.Validation("Several shipment receipts match; specify the shipment part.");
        var receipt = receiptRows[0].Receipt;
        var receiptItem = receiptRows[0].Item;
        if (now > receipt.ConfirmedAt.AddDays(await ClaimWindowDaysAsync(ct)))
            throw ComplaintOperationException.Conflict("Đã quá hạn gửi yêu cầu cho phần giao này.");
        var isMissingBatchReference = issueType == "Shortage" && data.RequestType == "Complaint" && !data.RequiresCollection
            && label.Label.Id == receiptItem.BatchQrLabelId
            && receiptItem.ExpectedQuantity > receiptItem.ReceivedQuantity + receiptItem.DamagedQuantity;
        if (!isMissingBatchReference && !await db.ReceiptConfirmationQrLabelRecords.AnyAsync(l => l.ReceiptConfirmationId == receipt.Id && l.BatchQrLabelId == label.Label.Id, ct))
            throw ComplaintOperationException.Validation("Tem không thuộc phiếu nhận của phần hàng này.");
        var shipment = await db.ShipmentRecords.SingleOrDefaultAsync(x => x.Id == receipt.ShipmentId && x.SalesOrderId == order.Id, ct)
            ?? throw ComplaintOperationException.Conflict("The receipt shipment part was not found.");
        var requestedAllocationId = data.AllocationId ?? data.AllocationPlanPriceId;
        var expected = receiptItem.ExpectedQuantity;
        var received = receiptItem.ReceivedQuantity + receiptItem.DamagedQuantity;
        Allocation allocation;
        if (shipment.RetryOfShipmentId.HasValue)
        {
            var matches = (await RedeliveryTargetsAsync(order.Id, shipment.Id, receipt.ConfirmedAt, ct)).Where(row =>
                row.BatchId == receiptItem.BatchId && row.LabelId == label.Label.Id &&
                (!requestedAllocationId.HasValue || row.Target.AllocationId == requestedAllocationId)).ToArray();
            if (matches.Length != 1)
                throw ComplaintOperationException.Validation("Tem chưa khớp với phần phân bổ giá gốc của phiếu giao lại.");
            if (issueType == "Shortage")
                throw ComplaintOperationException.Validation("Phiếu giao lại này đã xác nhận nhận đủ. Hãy chọn hàng hỏng hoặc trả hàng.");
            var match = matches[0];
            expected = match.Target.ExpectedQuantity;
            received = match.Target.ReceivedQuantity;
            allocation = await db.AllocationRecords.AsNoTracking().SingleAsync(row => row.Id == match.Target.AllocationId, ct);
        }
        else
        {
            allocation = await (from item in db.PickingItemRecords.AsNoTracking()
                                join source in db.AllocationRecords.AsNoTracking() on item.AllocationId equals source.Id
                                where shipment.PickingListId.HasValue && item.PickingListId == shipment.PickingListId.Value &&
                                      source.SalesOrderLineId == receiptItem.SalesOrderLineId && item.SourceBatchId == receiptItem.BatchId
                                select source).SingleOrDefaultAsync(ct)
                ?? throw ComplaintOperationException.Conflict("The received batch is not linked to an allocation price.");
        }
        if (requestedAllocationId.HasValue && requestedAllocationId.Value != allocation.Id)
            throw ComplaintOperationException.Validation("Allocation does not belong to the shipment batch.");
        BilledLot? billed = null;
        if (await IsDeliveryBillingAsync(order.Id, ct))
        {
            billed = (await BilledLots(order.Id).ToArrayAsync(ct)).SingleOrDefault(l =>
                l.ShipmentId == shipment.Id && l.BatchId == receiptItem.BatchId)
                ?? throw ComplaintOperationException.Conflict("Phần hàng này chưa có số lượng được tính tiền trên hóa đơn.");
            expected = received = Math.Min(expected, billed.Quantity);
            if (issueType == "Shortage" && data.ActualQuantity >= expected)
                throw ComplaintOperationException.Conflict("Phần thiếu đã được loại khỏi hóa đơn khi xác nhận nhận hàng.");
        }
        var affected = data.RequestType == "Complaint" ? expected - data.ActualQuantity : data.AffectedQuantity ?? 0;
        if (affected <= 0 || decimal.Truncate(affected) != affected)
            throw ComplaintOperationException.Validation("Số thùng yêu cầu phải là số nguyên lớn hơn 0.");
        if (billed == null && isMissingBatchReference && affected > receiptItem.ExpectedQuantity - receiptItem.ReceivedQuantity - receiptItem.DamagedQuantity)
            throw ComplaintOperationException.Validation("Số thùng thiếu vượt số đã ghi nhận trên phiếu nhận.");
        var actual = expected - affected;
        if (actual < 0 || data.ActualQuantity > expected)
            throw ComplaintOperationException.Validation("Actual quantity cannot exceed the received expectation.");
        var unitPrice = billed?.UnitPrice ?? (allocation.AllocatedQuantity == 0 ? 0 : allocation.NetAmount / allocation.AllocatedQuantity);
        var adjustment = data.SettlementMethod == "None" ? 0 : Money(affected * unitPrice);
        var previous = await ClaimBudgets().Where(row => row.AllocationId == allocation.Id).ToArrayAsync(ct);
        var local = previous.Where(row => row.ShipmentId == shipment.Id && row.BatchId == receiptItem.BatchId &&
            (!shipment.RetryOfShipmentId.HasValue || row.LabelId == label.Label.Id)).ToArray();
        if (data.CartonCodes is { } codes)
        {
            if (issueType == "Shortage" || data.ShipmentId is null || requestedAllocationId is null ||
                codes.Length == 0 || codes.Length != affected || !codes.Contains(data.LabelCode, StringComparer.Ordinal) ||
                codes.Any(string.IsNullOrWhiteSpace) || codes.Distinct(StringComparer.Ordinal).Count() != codes.Length)
                throw ComplaintOperationException.Validation("Danh sách QR phải có một mã cho mỗi thùng thuộc chuyến giao.");
            if (shipment.RetryOfShipmentId.HasValue && (codes.Length != 1 || label.Label.Quantity != 1))
                throw ComplaintOperationException.Validation("Chọn từng tem thuộc phân bổ của phiếu giao lại.");
            var linkedCount = await (from link in db.ReceiptConfirmationQrLabelRecords
                join carton in db.BatchQrLabelRecords on link.BatchQrLabelId equals carton.Id
                where link.ReceiptConfirmationId == receipt.Id && carton.BatchId == receiptItem.BatchId
                    && carton.Quantity == 1 && carton.Status == QrLabelStatuses.Delivered && codes.Contains(carton.QrCode)
                select carton.QrCode).Distinct().CountAsync(ct);
            if (linkedCount != codes.Length)
                throw ComplaintOperationException.Validation("Có QR thùng không thuộc phần hàng đã nhận của chuyến giao.");
            var alreadyClaimed = previous.SelectMany(p => p.CartonCodes ?? []).ToHashSet(StringComparer.Ordinal);
            if (codes.Any(alreadyClaimed.Contains))
                throw ComplaintOperationException.Conflict("Có thùng đã được gửi trong một yêu cầu khác.");
        }
        if (data.RequestType == "Complaint" && !data.RequestId.HasValue && local.Length > 0)
            throw ComplaintOperationException.Conflict("Phần hàng này đã có yêu cầu. Vui lòng kiểm tra trước khi gửi lại.");
        var needsCollection = data.RequiresCollection || data.RequestType == "DamagedCollection";
        if (issueType == "Shortage" && data.RequestType == "Complaint" && needsCollection)
            throw ComplaintOperationException.Validation("Hàng giao thiếu không có hàng để thu hồi.");
        var physical = data.RequestType != "Complaint" || needsCollection;
        if (physical && affected + local.Where(row => row.RequestType != "Complaint" || row.RequiresCollection).Sum(row => row.Quantity) > received)
            throw ComplaintOperationException.Conflict("Số thùng trả/thu hồi vượt phần hàng đã nhận còn đủ điều kiện.");
        if (local.Sum(row => row.Quantity) + affected > expected ||
            previous.Sum(row => row.Quantity) + affected > allocation.AllocatedQuantity ||
            (billed == null && previous.Sum(row => row.AdjustmentAmount) + adjustment > Money(allocation.NetAmount)))
            throw ComplaintOperationException.Conflict("Tổng hàng/tiền khiếu nại vượt hạn mức của phần phân bổ gốc.");
        if (billed != null)
            adjustment = await InvoiceAdjustmentAsync(billed, affected, null, ct);
        var discrepancy = new ReceiptDiscrepancy { Id = Guid.NewGuid(), Code = await BusinessDocumentNumbers.NextCodeAsync(db, "KN", now, ct),
            SalesOrderId = order.Id, ReceiptConfirmationId = receipt.Id,
            ReportedByRetailerUserId = actor, Status = "Submitted", Note = data.Note, ReportedAt = now,
            RequestType = data.RequestType, SettlementMethod = data.SettlementMethod, RequestedQuantity = affected,
            ReasonCode = reason.Code, ReasonName = reason.Name,
            RequestedHandling = handling.Code, RequestedHandlingName = handling.Name,
            RequiresCollection = needsCollection, RequestId = data.RequestId, RequestHash = hash };
        db.ReceiptDiscrepancyRecords.Add(discrepancy);
        db.ReceiptDiscrepancyItemRecords.Add(new ReceiptDiscrepancyItem { Id = Guid.NewGuid(), ReceiptDiscrepancyId = discrepancy.Id,
            BatchId = receiptItem.BatchId, ShipmentId = shipment.Id, AllocationId = allocation.Id, BatchQrLabelId = label.Label.Id,
            CartonCodes = data.CartonCodes,
            IssueType = issueType,
            ExpectedQuantity = expected, ActualReceivedQuantity = actual,
            FinalUnitPrice = unitPrice, AdjustmentAmount = adjustment,
            EvidenceBlobUrl = data.EvidenceUrl, Note = data.Note });
        await db.SaveChangesAsync(ct);
        return discrepancy;
    }

    public async Task<IReadOnlyCollection<ComplaintResult>> ListAsync(Guid actor, string role, CancellationToken ct)
    {
        var q = from d in db.ReceiptDiscrepancyRecords.AsNoTracking()
                join o in db.SalesOrderRecords.AsNoTracking() on d.SalesOrderId equals o.Id
                join r in db.RetailerRecords.AsNoTracking() on o.RetailerId equals r.Id
                join i in ReadItems() on d.Id equals i.ReceiptDiscrepancyId
                join b in db.BatchRecords.AsNoTracking() on i.BatchId equals b.Id into batches
                from b in batches.DefaultIfEmpty()
                join p in db.ProductRecords.AsNoTracking() on b.ProductId equals p.Id into products
                from p in products.DefaultIfEmpty()
                join own in db.BatchQrLabelRecords.AsNoTracking() on i.BatchQrLabelId equals (Guid?)own.Id into ownLabels
                from own in ownLabels.DefaultIfEmpty()
                // Kept apart from the direct label: joining both with OR scans every label for each request.
                from legacy in db.BatchQrLabelRecords.AsNoTracking().Where(l =>
                    i.BatchQrLabelId == null && l.BatchId == i.BatchId && db.ReceiptConfirmationQrLabelRecords.Any(
                        link => link.ReceiptConfirmationId == d.ReceiptConfirmationId && link.BatchQrLabelId == l.Id))
                    .OrderByDescending(x => x.UpdatedAt).Take(1).DefaultIfEmpty()
                join s in db.ShipmentRecords.AsNoTracking() on i.ShipmentId equals (Guid?)s.Id into shipments
                from s in shipments.DefaultIfEmpty()
                select new { d, o, r, i, p, LabelCode = own != null ? own.QrCode : legacy != null ? legacy.QrCode : null, ShipmentCode = s == null ? null : s.ShipmentCode,
                    ShipmentWarehouseId = s == null ? (Guid?)null : s.WarehouseId };
        if (role == SystemRoles.Retailer)
        {
            var retailerId = await db.RetailerRecords.Where(x => x.UserAccountId == actor).Select(x => (Guid?)x.Id).SingleOrDefaultAsync(ct)
                ?? throw ComplaintOperationException.Forbidden("The account is not linked to a retailer.");
            q = q.Where(x => x.r.Id == retailerId);
        }
        var rows = await q.OrderByDescending(x => x.d.ReportedAt).ToArrayAsync(ct);
        var ids = rows.Select(x => x.d.Id).ToArray();
        var podOrigins = (await db.AuditLogRecords.AsNoTracking().Where(a => a.EntityName == nameof(ReceiptDiscrepancy) &&
            a.Action == PodClaimOrigin.AuditAction && ids.Contains(a.EntityId)).ToArrayAsync(ct))
            .ToDictionary(a => a.EntityId, a => PodClaimOrigin.Read(a.NewValues));
        var documents = await db.ReturnHandlingDocumentRecords.AsNoTracking().Where(x => ids.Contains(x.ReceiptDiscrepancyId)).ToArrayAsync(ct);
        var returns = await db.Set<WarehouseReturnReceipt>().AsNoTracking()
            .Where(row => row.SourceKind == "Claim" && ids.Contains(row.SourceId))
            .Select(row => new { row.SourceId, row.Code, row.Status, row.Id, row.Version, row.ReceivedQuantity, row.CollectionRetryAt, row.CartonsJson, row.WarehouseId }).ToDictionaryAsync(row => row.SourceId, ct);
        var warehouseIds = rows.Where(x => x.ShipmentWarehouseId.HasValue).Select(x => x.ShipmentWarehouseId!.Value)
            .Concat(returns.Values.Select(x => x.WarehouseId)).Distinct().ToArray();
        var warehouses = await db.WarehouseRecords.AsNoTracking().Where(x => warehouseIds.Contains(x.Id))
            .Select(x => new { x.Id, x.Code, x.Name }).ToDictionaryAsync(x => x.Id, ct);
        var refundIds = rows.Where(row => row.d.RefundId.HasValue).Select(row => row.d.RefundId!.Value).Distinct().ToArray();
        var refunds = await db.ManualRefundRecords.AsNoTracking().Where(row => refundIds.Contains(row.Id))
            .ToDictionaryAsync(row => row.Id, row => row.Status, ct);
        var replacements = await db.Set<ReplacementCase>().AsNoTracking().Where(row => ids.Contains(row.ReceiptDiscrepancyId))
            .Select(row => new
            {
                row.ReceiptDiscrepancyId, row.Status,
                ShipmentId = db.ShipmentRecords.Where(part => part.ReplacementCaseId == row.Id)
                    .OrderByDescending(part => part.CreatedAt).Select(part => (Guid?)part.Id).FirstOrDefault()
            }).ToDictionaryAsync(row => row.ReceiptDiscrepancyId, ct);
        var requests = (await db.AuditLogRecords.AsNoTracking()
            .Where(a => a.EntityName == nameof(ReceiptDiscrepancy) && a.Action == "ComplaintEvidenceRequested" && ids.Contains(a.EntityId))
            .OrderByDescending(a => a.CreatedAt).ToArrayAsync(ct))
            .GroupBy(a => a.EntityId).ToDictionary(g => g.Key, g => g.First());
        var waitingIds = rows.Where(row => row.d.Status == "UnderReview").Select(row => row.d.Id).Distinct().ToArray();
        var lastUploads = await db.ComplaintEvidenceRecords.AsNoTracking()
            .Where(x => waitingIds.Contains(x.ReceiptDiscrepancyId))
            .GroupBy(x => x.ReceiptDiscrepancyId).Select(g => new { g.Key, At = g.Max(x => x.UploadedAt) })
            .ToDictionaryAsync(x => x.Key, x => x.At, ct);
        // Only images uploaded after the latest request answer it; a new request waits again.
        DateTimeOffset? EvidenceSuppliedAt(Guid id) =>
            requests.GetValueOrDefault(id) is { } request && lastUploads.TryGetValue(id, out var at) && at > request.CreatedAt ? at : null;
        return rows.Select(x => ToResult(x.d, x.o.OrderCode, x.r.Code, x.r.Name, x.p?.Sku ?? "", x.p?.Name ?? "", x.i, x.i.CartonCodes?.FirstOrDefault() ?? x.LabelCode, x.i.EvidenceBlobUrl,
            x.d.Status == "UnderReview" ? requests.GetValueOrDefault(x.d.Id)?.Reason : null) with {
                EvidenceSuppliedAt = EvidenceSuppliedAt(x.d.Id),
                Origin = podOrigins.ContainsKey(x.d.Id) ? "POD" : "AfterReceipt",
                LabelCode = podOrigins.ContainsKey(x.d.Id) && x.i.IssueType == "Shortage" ? null : x.i.CartonCodes?.FirstOrDefault() ?? x.LabelCode,
                GoodsCustody = podOrigins.GetValueOrDefault(x.d.Id)?.GoodsCustody,
                RootSalesOrderId = podOrigins.GetValueOrDefault(x.d.Id)?.RootSalesOrderId,
                OrderPaymentMethod = x.o.PaymentMethod,
                ShipmentCode = x.ShipmentCode,
                ShipmentWarehouseId = x.ShipmentWarehouseId,
                ShipmentWarehouseCode = x.ShipmentWarehouseId is { } sourceId ? warehouses.GetValueOrDefault(sourceId)?.Code : null,
                ShipmentWarehouseName = x.ShipmentWarehouseId is { } sourceNameId ? warehouses.GetValueOrDefault(sourceNameId)?.Name : null,
                ReturnWarehouseId = returns.GetValueOrDefault(x.d.Id)?.WarehouseId,
                ReturnWarehouseCode = returns.GetValueOrDefault(x.d.Id) is { } returnRow ? warehouses.GetValueOrDefault(returnRow.WarehouseId)?.Code : null,
                ReturnWarehouseName = returns.GetValueOrDefault(x.d.Id) is { } returnNameRow ? warehouses.GetValueOrDefault(returnNameRow.WarehouseId)?.Name : null,
                CartonCodes = x.i.CartonCodes ?? [],
                RefundStatus = x.d.RefundId is { } refundId ? refunds.GetValueOrDefault(refundId) : null,
                WarehouseReturnStatus = returns.GetValueOrDefault(x.d.Id)?.Status,
                WarehouseReturnCode = returns.GetValueOrDefault(x.d.Id)?.Code,
                WarehouseReturnId = returns.GetValueOrDefault(x.d.Id)?.Id,
                ZeroCollectionWaived = x.d.ZeroCollectionWaived,
                WarehouseReturnReceivedQuantity = returns.GetValueOrDefault(x.d.Id)?.ReceivedQuantity,
                ReturnRemainingQrCodes = returns.GetValueOrDefault(x.d.Id)?.CartonsJson is { } json
                    ? (JsonSerializer.Deserialize<WarehouseReturnCarton[]>(json) ?? [])
                        .Where(row => !row.Posted && row.SourceQrCode != null).Select(row => row.QrCode).ToArray() : [],
                CollectionRetryAt = returns.GetValueOrDefault(x.d.Id)?.CollectionRetryAt,
                WarehouseReturnVersion = returns.GetValueOrDefault(x.d.Id)?.Version,
                ReplacementShipmentId = replacements.GetValueOrDefault(x.d.Id)?.ShipmentId,
                ReplacementStatus = replacements.GetValueOrDefault(x.d.Id)?.Status,
                Documents = documents.Where(d => d.ReceiptDiscrepancyId == x.d.Id).Select(DocumentResult).ToArray()
            }).ToArray();
    }

    public async Task<ComplaintResult> ResolveAsync(Guid id, Guid actor, ResolveComplaintData data, DateTimeOffset now, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(data.Result))
            throw ComplaintOperationException.Validation("Vui lòng nhập lý do / ghi chú khi xử lý khiếu nại.");
        if (data.ResolutionType is not (null or "FinancialAdjustment" or "Replacement"))
            throw ComplaintOperationException.Validation("Phương án xử lý không hợp lệ.");
        var replacement = data.ResolutionType == "Replacement";
        var row = await (from d in db.ReceiptDiscrepancyRecords join o in db.SalesOrderRecords on d.SalesOrderId equals o.Id
                         join r in db.RetailerRecords on o.RetailerId equals r.Id join i in db.ReceiptDiscrepancyItemRecords on d.Id equals i.ReceiptDiscrepancyId
                         join b in db.BatchRecords on i.BatchId equals b.Id join p in db.ProductRecords on b.ProductId equals p.Id
                         where d.Id == id select new { d, o, r, i, p }).SingleOrDefaultAsync(ct)
            ?? throw ComplaintOperationException.NotFound("Complaint was not found.");
        var fromPod = await db.AuditLogRecords.AnyAsync(a => a.EntityName == nameof(ReceiptDiscrepancy) &&
            a.EntityId == id && a.Action == PodClaimOrigin.AuditAction, ct);
        if (fromPod && data.Approved && (replacement || data.SettlementMethod is not (null or "None")))
            throw ComplaintOperationException.Validation("Hàng từ POD chưa tính tiền: không cấn trừ, hoàn tiền hoặc xuất đổi miễn phí. Lập lịch DO giao tiếp trên đơn gốc nếu cần.");
        if (fromPod && !data.ExpectedVersion.HasValue)
            throw ComplaintOperationException.Validation("Cần phiên bản hiện tại của hồ sơ POD.");
        if (row.d.Status == "Cancelled")
            throw ComplaintOperationException.Conflict("Khiếu nại đã được Retailer hủy.");
        if (row.d.Status is "Approved" or "Rejected" or "Resolved")
        {
            if ((row.d.Status != "Rejected") != data.Approved)
                throw ComplaintOperationException.Conflict("Khiếu nại đã chốt kết quả, không thể đổi quyết định.");
            if (data.ApprovedQuantity.HasValue && data.ApprovedQuantity != row.d.ApprovedQuantity ||
                !replacement && data.SettlementMethod is not null && data.SettlementMethod != row.d.ApprovedSettlementMethod ||
                data.ResolutionType is not null && data.ResolutionType != row.d.ResolutionType)
                throw ComplaintOperationException.Conflict("Yêu cầu đã được duyệt với phương án khác.");
            return await ResultAsync(id, ct);
        }
        if (data.ExpectedVersion.HasValue && data.ExpectedVersion != row.d.Version)
            throw ComplaintOperationException.Conflict("Yêu cầu đã thay đổi, hãy tải lại trước khi xử lý.");
        if (row.d.RequestType != "Complaint" && !data.ExpectedVersion.HasValue)
            throw ComplaintOperationException.Validation("Cần phiên bản hiện tại của yêu cầu.");
        var approvedQuantity = data.ApprovedQuantity ?? row.d.RequestedQuantity;
        var settlement = replacement || fromPod ? "None" : data.SettlementMethod ?? row.d.SettlementMethod;
        if (data.Approved && (approvedQuantity <= 0 || decimal.Truncate(approvedQuantity) != approvedQuantity || approvedQuantity > row.d.RequestedQuantity))
            throw ComplaintOperationException.Validation("Số thùng được duyệt phải nguyên, lớn hơn 0 và không vượt số yêu cầu.");
        if (data.Approved && !replacement && !fromPod && settlement != RequiredSettlement(row.o.PaymentMethod))
            throw ComplaintOperationException.Validation("Phương án bồi hoàn không đúng với phương thức thanh toán của đơn.");
        if (data.WaivePhysicalHandling && string.IsNullOrWhiteSpace(data.WaiverReason))
            throw ComplaintOperationException.Validation("Miễn xử lý hàng thực tế phải có lý do.");
        if (data.Result.Length > 2000 || data.WaiverReason?.Length > 1000)
            throw ComplaintOperationException.Validation("Ghi chú tối đa 2000 ký tự, lý do miễn xử lý tối đa 1000 ký tự.");
        // Changing a collection-only request to compensation must reserve the financial budget too.
        var approvedAdjustment = 0m;
        if (data.Approved && !fromPod)
        {
            var other = await ClaimBudgets(id).Where(item => item.AllocationId == row.i.AllocationId).ToArrayAsync(ct);
            var redelivery = await db.ShipmentRecords.AnyAsync(part => part.Id == row.i.ShipmentId && part.RetryOfShipmentId != null, ct);
            var local = other.Where(item => item.ShipmentId == row.i.ShipmentId && item.BatchId == row.i.BatchId &&
                (!redelivery || item.LabelId == row.i.BatchQrLabelId));
            var original = await db.AllocationRecords.AsNoTracking().SingleOrDefaultAsync(a => a.Id == row.i.AllocationId, ct);
            var unitPrice = original is { AllocatedQuantity: > 0 }
                ? original.NetAmount / original.AllocatedQuantity : row.i.FinalUnitPrice;
            var billed = original?.BillingPricePartsJson == null ? null :
                (await BilledLots(row.o.Id).ToArrayAsync(ct)).SingleOrDefault(l => l.ShipmentId == row.i.ShipmentId && l.BatchId == row.i.BatchId)
                ?? throw ComplaintOperationException.Conflict("Không tìm thấy phần hàng đã lập hóa đơn.");
            approvedAdjustment = settlement == "None" ? 0 : billed == null ? Money(approvedQuantity * unitPrice)
                : await InvoiceAdjustmentAsync(billed, approvedQuantity, id, ct);
            if (local.Sum(item => item.Quantity) + approvedQuantity > row.i.ExpectedQuantity ||
                (original is not null && (other.Sum(item => item.Quantity) + approvedQuantity > original.AllocatedQuantity ||
                    (settlement != "None" && billed == null && other.Sum(item => item.AdjustmentAmount) + approvedAdjustment > Money(original.NetAmount)))))
                throw ComplaintOperationException.Conflict("Phần hàng không còn đủ hạn mức bồi hoàn; hãy tải lại các yêu cầu liên quan.");
        }
        var oldStatus = row.d.Status;
        row.d.Status = data.Approved ? "Approved" : "Rejected";
        row.d.ReviewedByUserId = actor; row.d.ReviewedAt = now;
        row.d.ResolvedAt = data.Approved ? null : now; row.d.Note = data.Result.Trim(); row.d.Version++;
        if (data.Approved)
        {
            row.d.ApprovedQuantity = approvedQuantity;
            row.d.ApprovedSettlementMethod = settlement;
            row.i.AdjustmentAmount = approvedAdjustment;
            row.d.ResolutionType = replacement ? "Replacement" : "FinancialAdjustment";
            var physical = row.d.RequestType != "Complaint" || row.d.RequiresCollection ||
                (replacement && row.i.IssueType == "Damaged");
            if (replacement && physical) row.d.RequiresCollection = true;
            row.d.PhysicalHandlingCompleted = !physical || data.WaivePhysicalHandling;
            row.d.WarehouseReceiptRequired = physical && !data.WaivePhysicalHandling;
            if (row.d.PhysicalHandlingCompleted) row.d.HandledQuantity = approvedQuantity;
            if (physical)
            {
                async Task AddDocumentAsync(string kind, string prefix) => db.ReturnHandlingDocumentRecords.Add(new() {
                    Id = Guid.NewGuid(), ReceiptDiscrepancyId = id, Kind = kind,
                    Code = await BusinessDocumentNumbers.NextCodeAsync(db, prefix, now, ct),
                    ApprovedQuantity = approvedQuantity, CreatedAt = now,
                    Status = data.WaivePhysicalHandling ? "Waived" : "Pending",
                    ActualQuantity = data.WaivePhysicalHandling ? approvedQuantity : null,
                    CompletedAt = data.WaivePhysicalHandling ? now : null,
                    CompletedByUserId = data.WaivePhysicalHandling ? actor : null,
                    Note = data.WaivePhysicalHandling ? data.WaiverReason?.Trim() : null
                });
                if (row.d.RequestType == "Return" || !replacement) await AddDocumentAsync("ReturnOrder", "RT");
                if (row.d.RequiresCollection) await AddDocumentAsync("CollectionOrder", "TH");
            }
            if (replacement)
            {
                var warehouseId = await db.ShipmentRecords.Where(item => item.Id == row.i.ShipmentId)
                    .Select(item => (Guid?)item.WarehouseId).SingleOrDefaultAsync(ct)
                    ?? throw ComplaintOperationException.Conflict("Không tìm thấy kho của phần giao cần giao bù.");
                db.Set<ReplacementCase>().Add(new ReplacementCase
                {
                    Id = Guid.NewGuid(), ReceiptDiscrepancyId = id, WarehouseId = warehouseId,
                    ApprovedAt = now, CreatedAt = now, UpdatedAt = now
                });
            }
        }
        Audit(actor, data.Approved ? replacement ? "ApproveClaimReplacement" : "ApproveClaimFinancial" : "RejectClaim", row.d, oldStatus, data.Result, now);
        await db.SaveChangesAsync(ct);
        return await ResultAsync(id, ct);
    }

    public async Task MarkFinancialAdjustmentAppliedAsync(Guid id, CancellationToken ct)
    {
        var discrepancy = await db.ReceiptDiscrepancyRecords.SingleOrDefaultAsync(
            item => item.Id == id, ct)
            ?? throw ComplaintOperationException.NotFound("Complaint was not found.");
        discrepancy.ResolutionType = "FinancialAdjustment";
        discrepancy.FinancialAdjustmentApplied = true;
        await db.SaveChangesAsync(ct);
    }

    public async Task<ComplaintResult> CompleteHandlingAsync(Guid id, Guid actor, CompleteRequestHandlingData data, DateTimeOffset now, CancellationToken ct)
    {
        var completedAt = new DateTimeOffset(data.CompletedAt.UtcTicks - data.CompletedAt.UtcTicks % 10, TimeSpan.Zero);
        var d = await db.ReceiptDiscrepancyRecords.SingleOrDefaultAsync(x => x.Id == id, ct)
            ?? throw ComplaintOperationException.NotFound("Không tìm thấy yêu cầu.");
        var docs = await db.ReturnHandlingDocumentRecords.Where(x => x.ReceiptDiscrepancyId == id).ToArrayAsync(ct);
        if (d.PhysicalHandlingCompleted)
        {
            if (d.HandledQuantity != data.ActualQuantity || docs.Any(x => x.Status != "Completed" || x.Note != data.Note.Trim() || x.EvidenceReference != data.EvidenceReference.Trim() || x.CompletedAt != completedAt))
                throw ComplaintOperationException.Conflict("Yêu cầu đã chốt xử lý với nội dung khác.");
            return await ResultAsync(id, ct);
        }
        if (d.Status != "Approved" || docs.Length == 0)
            throw ComplaintOperationException.Conflict("Chỉ xác nhận phiếu đã được Admin duyệt và đang chờ xử lý hàng.");
        if (d.Version != data.ExpectedVersion) throw ComplaintOperationException.Conflict("Yêu cầu đã thay đổi, hãy tải lại.");
        var verified = await db.Set<WarehouseReturnReceipt>().AsNoTracking().SingleOrDefaultAsync(row =>
            row.SourceKind == "Claim" && row.SourceId == id, ct);
        if (d.WarehouseReceiptRequired || verified is not null)
        {
            if (verified?.Status != "Posted" || data.ActualQuantity != verified.ReceivedQuantity ||
                data.EvidenceReference != verified.Code || verified.PostedAt != completedAt)
                throw ComplaintOperationException.Conflict("Cần phiếu hàng về đã ghi sổ đúng số lượng, mã và thời điểm xác nhận của kho.");
        }
        if (data.ActualQuantity < 0 || decimal.Truncate(data.ActualQuantity) != data.ActualQuantity || data.ActualQuantity > d.ApprovedQuantity)
            throw ComplaintOperationException.Validation("Số thùng xử lý thực tế phải nguyên, từ 0 đến số được duyệt.");
        if (string.IsNullOrWhiteSpace(data.Note) || data.Note.Length > 1000 || string.IsNullOrWhiteSpace(data.EvidenceReference) || data.EvidenceReference.Length > 2000)
            throw ComplaintOperationException.Validation("Cần ghi chú và bằng chứng xử lý thực tế (tối đa 1000/2000 ký tự).");
        if (completedAt > now || completedAt < d.ReviewedAt)
            throw ComplaintOperationException.Validation("Ngày xử lý phải sau lúc duyệt và không ở tương lai.");
        foreach (var doc in docs)
        {
            doc.Status = "Completed"; doc.ActualQuantity = data.ActualQuantity; doc.CompletedAt = completedAt;
            doc.CompletedByUserId = actor; doc.Note = data.Note.Trim(); doc.EvidenceReference = data.EvidenceReference.Trim();
        }
        d.HandledQuantity = data.ActualQuantity; d.PhysicalHandlingCompleted = true; d.Version++;
        var item = await db.ReceiptDiscrepancyItemRecords.SingleAsync(i => i.ReceiptDiscrepancyId == id, ct);
        var allocation = await db.AllocationRecords.AsNoTracking().SingleOrDefaultAsync(row => row.Id == item.AllocationId, ct);
        var unitPrice = allocation is { AllocatedQuantity: > 0 }
            ? allocation.NetAmount / allocation.AllocatedQuantity : item.FinalUnitPrice;
        var billed = allocation?.BillingPricePartsJson == null ? null :
            (await BilledLots(d.SalesOrderId).ToArrayAsync(ct)).SingleOrDefault(l => l.ShipmentId == item.ShipmentId && l.BatchId == item.BatchId)
            ?? throw ComplaintOperationException.Conflict("Không tìm thấy phần hàng đã lập hóa đơn.");
        // Closing a short collection can still credit everything approved; the received quantity stays as counted.
        var settledQuantity = d.ZeroCollectionWaived ? d.ApprovedQuantity ?? data.ActualQuantity : data.ActualQuantity;
        item.AdjustmentAmount = d.ApprovedSettlementMethod == "None" ? 0 : billed == null ?
            Money(settledQuantity * unitPrice) : await InvoiceAdjustmentAsync(billed, settledQuantity, id, ct);
        Audit(actor, "RequestHandlingCompleted", d, d.Status, data.Note, now);
        await db.SaveChangesAsync(ct);
        return await ResultAsync(id, ct);
    }

    public async Task<PendingComplaintHandling[]> ListPendingHandlingAsync(CancellationToken ct) =>
        await (from claim in db.ReceiptDiscrepancyRecords.AsNoTracking()
            join payment in db.PaymentRecords on claim.SalesOrderId equals payment.SalesOrderId
            join receipt in db.Set<WarehouseReturnReceipt>().Where(row => row.SourceKind == "Claim" && row.Status == "Posted")
                on claim.Id equals receipt.SourceId into receipts
            from receipt in receipts.DefaultIfEmpty()
            where claim.Status == "Approved" && claim.ReviewedByUserId != null &&
                ((claim.PhysicalHandlingCompleted && claim.ResolutionType != "Replacement" && !claim.FinancialAdjustmentApplied && payment.DeliveredDate != null) ||
                 (!claim.PhysicalHandlingCompleted && receipt != null))
            orderby claim.ReviewedAt
            select new PendingComplaintHandling(claim.Id, claim.ReviewedByUserId!.Value, claim.Version,
                claim.PhysicalHandlingCompleted ? null : (Guid?)receipt.Id,
                receipt == null ? null : receipt.Code,
                receipt == null ? null : (decimal?)receipt.ReceivedQuantity,
                receipt == null ? null : receipt.PostedAt)).ToArrayAsync(ct);

    public async Task RecordSettlementAsync(Guid id, decimal debtOffset, decimal refundAmount, Guid? refundId, DateTimeOffset now, CancellationToken ct)
    {
        var d = await db.ReceiptDiscrepancyRecords.SingleAsync(x => x.Id == id, ct);
        d.DebtOffsetAmount = debtOffset; d.RefundAmount = refundAmount; d.RefundId = refundId;
        d.FinancialAdjustmentApplied = d.ApprovedSettlementMethod != "None";
        d.Status = "Resolved"; d.ResolvedAt = now; d.Version++;
        await db.SaveChangesAsync(ct);
    }

    private async Task<ComplaintResult> ResultAsync(Guid id, CancellationToken ct) =>
        (await ListAsync(Guid.Empty, SystemRoles.Admin, ct)).Single(x => x.Id == id);
    private static decimal Money(decimal amount) => Math.Round(amount, 0, MidpointRounding.AwayFromZero);

    private static bool IsCredit(string? paymentMethod) =>
        string.Equals(paymentMethod, OrderPaymentMethods.Credit, StringComparison.OrdinalIgnoreCase);

    // Prepaid money is returned; credit compensation only reduces the order debt.
    private static string RequiredSettlement(string? paymentMethod) =>
        string.Equals(paymentMethod, OrderPaymentMethods.Prepaid, StringComparison.OrdinalIgnoreCase) ? "CashRefund"
        : IsCredit(paymentMethod) ? "DebtOffset"
        : throw ComplaintOperationException.Conflict("Đơn chưa có phương thức thanh toán hợp lệ.");

    // Shared with order completion: 0 or missing means requests close at receipt confirmation.
    public async Task<int> MaxEvidenceImagesAsync(CancellationToken ct)
    {
        var raw = await db.SystemConfigurationRecords.AsNoTracking()
            .Where(item => item.ConfigKey == BusinessConfigurationKeys.ComplaintMaxEvidenceImages && item.IsActive)
            .OrderByDescending(item => item.Version)
            .Select(item => item.ConfigValue)
            .FirstOrDefaultAsync(ct);
        return int.TryParse(raw, out var max) && max > 0 ? max : BusinessConfigurationKeys.DefaultComplaintMaxEvidenceImages;
    }

    private async Task<int> ClaimWindowDaysAsync(CancellationToken ct)
    {
        var raw = await db.SystemConfigurationRecords.AsNoTracking()
            .Where(item => item.ConfigKey == BusinessConfigurationKeys.OrderCompletionGraceDays && item.IsActive)
            .OrderByDescending(item => item.Version)
            .Select(item => item.ConfigValue)
            .FirstOrDefaultAsync(ct);
        return int.TryParse(raw, out var days) && days > 0 ? days : 0;
    }
    private static ReturnHandlingDocumentResult DocumentResult(ReturnHandlingDocument d) =>
        new(d.Id, d.Code, d.Kind, d.Status, d.ApprovedQuantity, d.ActualQuantity, d.CompletedAt, d.Note, d.EvidenceReference);

    public async Task CancelAsync(Guid id, Guid actor, DateTimeOffset now, CancellationToken ct)
    {
        var d = await FindOwnedComplaintAsync(id, actor, ct)
            ?? throw ComplaintOperationException.NotFound("Không tìm thấy khiếu nại của bạn.");
        if (d.Status == "Cancelled") return;
        if (d.Status is not ("Submitted" or "UnderReview"))
            throw ComplaintOperationException.Conflict("Khiếu nại đã có kết quả, không thể hủy.");
        var old = d.Status;
        // ResolvedAt closes the claim for the completion gate and frees the batch for a new claim.
        d.Status = "Cancelled"; d.ResolvedAt = now; d.Version++;
        Audit(actor, "CancelClaim", d, old, "Retailer hủy khiếu nại", now);
        await db.SaveChangesAsync(ct);
    }

    public async Task RequestEvidenceAsync(Guid id, Guid actor, string reason, DateTimeOffset now, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(reason))
            throw ComplaintOperationException.Validation("Vui lòng nhập lý do yêu cầu bổ sung bằng chứng.");
        var d = await db.ReceiptDiscrepancyRecords.SingleOrDefaultAsync(x => x.Id == id, ct)
            ?? throw ComplaintOperationException.NotFound("Complaint was not found.");
        if (d.Status is not ("Submitted" or "UnderReview"))
            throw ComplaintOperationException.Conflict("Khiếu nại đã có kết quả, không thể yêu cầu bổ sung.");
        var old = d.Status;
        d.Status = "UnderReview"; d.ReviewedByUserId = actor; d.Version++;
        Audit(actor, "ComplaintEvidenceRequested", d, old, reason.Trim(), now);
        await db.SaveChangesAsync(ct);
    }

    public async Task<ReceiptDiscrepancy?> FindOwnedComplaintAsync(Guid complaintId, Guid actorUserId, CancellationToken ct)
    {
        var complaint = await db.ReceiptDiscrepancyRecords.SingleOrDefaultAsync(x => x.Id == complaintId, ct);
        if (complaint is null) return null;
        // Retailer who reported it, or whose linked account owns it.
        if (complaint.ReportedByRetailerUserId == actorUserId) return complaint;
        var owns = await db.RetailerRecords
            .Join(db.SalesOrderRecords, r => r.Id, o => o.RetailerId, (r, o) => new { r.UserAccountId, o.Id })
            .AnyAsync(x => x.UserAccountId == actorUserId && x.Id == complaint.SalesOrderId, ct);
        return owns ? complaint : null;
    }

    public async Task AddEvidenceAsync(ComplaintEvidence evidence, CancellationToken ct)
    {
        db.ComplaintEvidenceRecords.Add(evidence);
        await db.SaveChangesAsync(ct);
    }

    public async Task<string?> RemoveEvidenceAsync(
        Guid complaintId, Guid evidenceId, Guid actor, DateTimeOffset now, CancellationToken ct)
    {
        var evidence = await db.ComplaintEvidenceRecords.SingleOrDefaultAsync(
            x => x.Id == evidenceId && x.ReceiptDiscrepancyId == complaintId, ct);
        if (evidence is null) return null;
        var claim = await db.ReceiptDiscrepancyRecords.SingleAsync(x => x.Id == complaintId, ct);
        db.ComplaintEvidenceRecords.Remove(evidence);
        Audit(actor, "ComplaintEvidenceRemoved", claim, claim.Status, evidence.FileName, now);
        await db.SaveChangesAsync(ct);
        return evidence.BlobKey;
    }

    public async Task<IReadOnlyCollection<ComplaintEvidence>> ListEvidenceAsync(Guid complaintId, CancellationToken ct) =>
        await db.ComplaintEvidenceRecords.AsNoTracking()
            .Where(x => x.ReceiptDiscrepancyId == complaintId)
            .OrderBy(x => x.UploadedAt)
            .ToArrayAsync(ct);

    public Task<ComplaintEvidence?> FindEvidenceAsync(Guid complaintId, Guid evidenceId, CancellationToken ct) =>
        db.ComplaintEvidenceRecords.AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == evidenceId && x.ReceiptDiscrepancyId == complaintId, ct);

    public Task<bool> IsEvidenceBlobReferencedAsync(string blobKey, CancellationToken ct) =>
        db.ComplaintEvidenceRecords.AnyAsync(x => x.BlobKey == blobKey, ct);

    private static ComplaintResult ToResult(ReceiptDiscrepancy d, string order, string retailerCode, string retailerName, string sku, string product, ReceiptDiscrepancyItem i, string? label, string? evidence, string? evidenceRequest = null) =>
        new ComplaintResult(d.Id, BusinessDocumentNumbers.DisplayCode(d.Code, "KN", d.Id), order, retailerCode, retailerName, sku, product, i.ExpectedQuantity, i.ActualReceivedQuantity, i.IssueType, d.Status is "Submitted" or "UnderReview" ? "Open" : d.Status, label, i.Note ?? d.Note, evidence, d.ReportedAt, d.Status is "Approved" or "Rejected" or "Resolved" ? d.Note : null, i.ShipmentId, i.AllocationPlanPriceId, i.FinalUnitPrice, i.AdjustmentAmount, d.SalesOrderId, i.AllocationId, d.ResolutionType == "FinancialAdjustment",
            d.ResolutionType, d.Status, evidenceRequest) with {
                FinancialAdjustmentApplied = d.FinancialAdjustmentApplied,
                RequestType = d.RequestType, SettlementMethod = d.SettlementMethod, ApprovedSettlementMethod = d.ApprovedSettlementMethod,
                ReasonCode = d.ReasonCode, ReasonName = d.ReasonName,
                RequestedHandling = d.RequestedHandling, RequestedHandlingName = d.RequestedHandlingName,
                RequestedQuantity = d.RequestedQuantity, ApprovedQuantity = d.ApprovedQuantity, HandledQuantity = d.HandledQuantity,
                RequiresCollection = d.RequiresCollection, PhysicalHandlingCompleted = d.PhysicalHandlingCompleted,
                WarehouseReceiptRequired = d.WarehouseReceiptRequired,
                DebtOffsetAmount = d.DebtOffsetAmount, RefundAmount = d.RefundAmount, RefundId = d.RefundId, Version = d.Version
            };

    private void Audit(Guid? actor, string action, ReceiptDiscrepancy d, string? oldStatus, string? reason, DateTimeOffset now) =>
        db.AuditLogRecords.Add(new AuditLog
        {
            Id = Guid.NewGuid(), UserAccountId = actor, EntityName = nameof(ReceiptDiscrepancy), EntityId = d.Id,
            Action = action,
            OldValues = System.Text.Json.JsonSerializer.Serialize(new { Status = oldStatus }),
            NewValues = System.Text.Json.JsonSerializer.Serialize(new { d.Status, d.ResolutionType, d.RequestType,
                d.ReasonCode, d.ReasonName, d.RequestedHandling, d.RequestedHandlingName,
                d.SettlementMethod, d.ApprovedSettlementMethod, d.RequestedQuantity, d.ApprovedQuantity,
                d.HandledQuantity, d.PhysicalHandlingCompleted, d.Version }),
            Reason = reason, CreatedAt = now
        });
}
