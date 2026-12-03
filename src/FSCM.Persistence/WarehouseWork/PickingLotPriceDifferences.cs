using System.Text.Json;
using FSCM.Application.Features.AllocationRuns;
using FSCM.Application.Features.Orders;
using FSCM.Application.Features.Picking;
using FSCM.Domain.Allocation;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace FSCM.Persistence.WarehouseWork;

public sealed record PickingLotPrice(decimal LockedAmount, decimal ReplacementAmount, decimal CompanyDifference,
    decimal RemainingShelfLifePercent, int DiscountTableVersion, DateTimeOffset PricedAt);

public sealed record PickingLotDifference(Guid OfferId, Guid OrderId, string OrderCode, string DocumentCode,
    string WarehouseCode, string Sku, string? OriginalBatchCode, string ReplacementBatchCode, decimal Quantity,
    PickingLotPrice Price, Guid ApprovedBy, string? ApproverName, DateTimeOffset AppliedAt);

public sealed record PickingLotDifferenceReport(decimal TotalDifference, int TotalCount, int Page, int PageSize,
    PickingLotDifference[] Items);

public sealed partial class WarehouseWorkService
{
    private const string LotCompanyDifferenceApplied = "PickingLotCompanyDifferenceApplied";

    public async Task<PickingLotPrice?> PreviewPickingLotPriceAsync(Guid id, Guid shortageId, ProposePickingLotRequest request,
        Guid actor, string role, CancellationToken ct)
    {
        if (role is not (SystemRoles.Admin or SystemRoles.Operator))
            throw PickingOperationException.Forbidden("Chỉ điều phối được kiểm tra giá đổi lô.");
        var document = await Find(id, ct);
        await Access(document.WarehouseId, actor, role, ct);
        Version(document, request.ExpectedVersion);
        EnsureOpenOrderPicking(document);
        return await PriceReplacementLotAsync(await LoadProposedLotAsync(document, shortageId, request.BatchCode, ct), ct);
    }

    private async Task<LotSource> LoadProposedLotAsync(WarehouseDocument document, Guid shortageId, string batchCode, CancellationToken ct)
    {
        var report = await db.AuditLogRecords.AsNoTracking().SingleOrDefaultAsync(row =>
            row.Id == shortageId && row.EntityId == document.Id && row.Action == ShortageReported, ct)
            ?? throw PickingOperationException.NotFound("Không tìm thấy báo thiếu.");
        var details = JsonSerializer.Deserialize<ShortageDetails>(report.NewValues!)!;
        var code = batchCode?.Trim();
        var batchId = await db.BatchRecords.Where(row => row.WarehouseId == document.WarehouseId && row.BatchCode == code)
            .Select(row => (Guid?)row.Id).SingleOrDefaultAsync(ct)
            ?? throw PickingOperationException.NotFound("Không tìm thấy mã lô tại kho này.");
        return await LoadLotSourceAsync(document.Id, details.LineId, batchId, ct);
    }

    private async Task<PickingLotPrice?> PriceReplacementLotAsync(LotSource source, CancellationToken ct)
    {
        if (source.Order.PaymentMethod != OrderPaymentMethods.Prepaid) return null;
        var allocation = source.Allocation;
        var ordinaryPrice = allocation.PostPromotionUnitPrice;
        if (ordinaryPrice is null)
        {
            if (allocation.ShelfLifeDiscountPerUnit is null &&
                (allocation.DiscountSourceType is "ShelfLife" or "Combined" ||
                 allocation.DiscountSourceCode?.StartsWith("HSD-", StringComparison.Ordinal) == true))
                throw PickingOperationException.Conflict("Giá gốc thiếu dữ liệu chiết khấu HSD. Cần đối soát trước khi đổi lô.");
            ordinaryPrice = Math.Round(allocation.NetAmount / source.Line.Quantity +
                (allocation.ShelfLifeDiscountPerUnit ?? 0), 2, MidpointRounding.AwayFromZero);
        }
        var product = await db.ProductRecords.AsNoTracking().SingleAsync(row => row.Id == source.Line.ProductId, ct);
        var pricing = allocationPricing ?? throw new InvalidOperationException("Thiếu bộ tính giá đổi lô.");
        var now = clock.GetUtcNow();
        var part = new PricingPart(allocation.SalesOrderLineId, source.Batch.Id, source.Batch.WarehouseId, product.Id,
            product.ProductCategoryId, source.Line.Sku, source.Line.Quantity, BatchExpiration.ExclusiveEnd(source.Batch.ExpirationDate),
            product.ShelfLifeHours, allocation.UnitPrice, ordinaryPrice.Value);
        var priced = (await pricing.PriceAsync(now, [new(source.Order.Id, source.Order.OrderCode, [part])], ct))
            .Orders.Single().Parts.Single();
        return new(allocation.NetAmount, priced.Amount, Math.Max(0, priced.Amount - allocation.NetAmount),
            priced.RemainingPercent, priced.DiscountTableVersion, now);
    }

    private async Task RecordCompanyDifferenceAsync(WarehouseDocument document, LotSource source, PickingLotOffer offer,
        PickingLotPrice price, Guid approver, CancellationToken ct)
    {
        var warehouseCode = await db.WarehouseRecords.Where(row => row.Id == document.WarehouseId)
            .Select(row => row.Code).SingleAsync(ct);
        var approverName = await db.UserAccountRecords.Where(row => row.Id == approver)
            .Select(row => row.FullName).SingleOrDefaultAsync(ct);
        var now = clock.GetUtcNow();
        var entry = new PickingLotDifference(offer.Id, source.Order.Id, source.Order.OrderCode, document.Code,
            warehouseCode, offer.Sku, source.Line.BatchCode, offer.BatchCode, offer.Quantity, price, approver, approverName, now);
        db.AuditLogRecords.Add(new AuditLog
        {
            Id = Guid.NewGuid(), EntityName = nameof(SalesOrder), EntityId = source.Order.Id,
            Action = LotCompanyDifferenceApplied, UserAccountId = approver, CreatedAt = now,
            Reason = "Công ty bù chênh lệch do đổi lô trên đơn trả trước", NewValues = JsonSerializer.Serialize(entry)
        });
    }

    public async Task<PickingLotDifferenceReport> ListPickingLotDifferencesAsync(DateOnly fromDate, DateOnly toDate,
        int page, string? search, string role, CancellationToken ct)
    {
        if (role is not (SystemRoles.Admin or SystemRoles.Operator))
            throw PickingOperationException.Forbidden("Bạn không có quyền xem khoản công ty bù.");
        if (toDate < fromDate || toDate.DayNumber - fromDate.DayNumber > 92 || fromDate == DateOnly.MinValue || toDate == DateOnly.MaxValue)
            throw PickingOperationException.Validation("Chọn khoảng ngày hợp lệ, tối đa 93 ngày.");
        const int pageSize = 20;
        var offset = TimeSpan.FromHours(7);
        var start = new DateTimeOffset(fromDate.ToDateTime(TimeOnly.MinValue), offset).ToUniversalTime();
        var end = new DateTimeOffset(toDate.AddDays(1).ToDateTime(TimeOnly.MinValue), offset).ToUniversalTime();
        var history = await db.AuditLogRecords.AsNoTracking()
            .Where(row => row.EntityName == nameof(SalesOrder) && row.Action == LotCompanyDifferenceApplied &&
                row.CreatedAt >= start && row.CreatedAt < end)
            .OrderByDescending(row => row.CreatedAt).ThenByDescending(row => row.Id).Select(row => row.NewValues!).ToArrayAsync(ct);
        var entries = history.Select(json => JsonSerializer.Deserialize<PickingLotDifference>(json)!).ToArray();
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            entries = entries.Where(row => row.OrderCode.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                row.Sku.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                row.ReplacementBatchCode.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                row.OriginalBatchCode?.Contains(term, StringComparison.OrdinalIgnoreCase) == true).ToArray();
        }
        page = Math.Clamp(page, 1, Math.Max(1, (entries.Length - 1) / pageSize + 1));
        return new(entries.Sum(row => row.Price.CompanyDifference), entries.Length, page, pageSize,
            entries.Skip((page - 1) * pageSize).Take(pageSize).ToArray());
    }
}
