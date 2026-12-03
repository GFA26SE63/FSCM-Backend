using FSCM.Application.Features.Inventory;

namespace FSCM.Application.Features.Stocktakes;

public static class StocktakeStatuses
{
    public const string Draft = "Draft", Submitted = "Submitted", Approved = "Approved", Rejected = "Rejected", Cancelled = "Cancelled";
}

public sealed record CreateStocktakeData(Guid OperationId, Guid WarehouseId, Guid[] BatchIds, string? Note);
public sealed record StocktakeCountData(Guid LineId, decimal? ActualQuantity, string? Reason, Guid[]? CountedLabelIds);
public sealed record SaveStocktakeCountsData(int ExpectedVersion, StocktakeCountData[] Lines);
public sealed record StocktakeActionData(int ExpectedVersion, string? Note);
public sealed record StocktakeWarehouse(Guid Id, string Code, string Name, Guid? RegionId = null, string? RegionName = null);
public sealed record StocktakeCandidate(Guid BatchId, string BatchCode, string Sku, string ProductName,
    DateOnly ExpirationDate, decimal PhysicalQuantity, decimal ReservedQuantity, decimal LockedQuantity, bool QrTracked);
public sealed record StocktakePage(StocktakeResult[] Items, int TotalCount, int Page, int PageSize);
public sealed record StocktakeResult(Guid Id, string Code, Guid WarehouseId, string WarehouseName,
    string Status, int Version, Guid CreatedByUserId, string CreatedByName, DateTimeOffset CreatedAt,
    DateTimeOffset SnapshotAt, DateTimeOffset? SubmittedAt, DateTimeOffset? ReviewedAt,
    string? ReviewedByName, string? Note, string? ReviewNote, int LineCount, int DifferenceCount, StocktakeLineResult[] Lines);
public sealed record StocktakeLineResult(Guid Id, Guid BatchId, string BatchCode, string Sku, string ProductName,
    DateOnly ExpirationDate, decimal SystemQuantity, decimal ReservedQuantity, decimal LockedQuantity,
    decimal? ActualQuantity, decimal? Difference, string? Reason, bool QrTracked, bool Stale, StocktakeLabelResult[] Labels);
public sealed record StocktakeLabelResult(Guid Id, string QrCode, decimal Quantity, string Status, bool Counted, bool Recoverable);

public static class StocktakeRules
{
    public static void ValidateCount(decimal? quantity)
    {
        if (quantity is < 0 or > 999_999_999 || quantity is { } value && decimal.Truncate(value) != value)
            throw InventoryOperationException.Validation("Số kiểm đếm phải là số thùng nguyên từ 0 đến 999.999.999.");
    }

    public static void ValidateSubmission(decimal? actual, decimal system, string? reason)
    {
        ValidateCount(actual);
        if (actual is null) throw InventoryOperationException.Validation("Cần xác nhận số đếm cho tất cả lô; nhập 0 nếu không còn hàng.");
        if (actual != system && string.IsNullOrWhiteSpace(reason))
            throw InventoryOperationException.Validation("Mỗi lô chênh lệch phải có lý do.");
    }

    public static void ValidateProtectedStock(decimal actual, decimal reserved, decimal locked)
    {
        if (actual < reserved + locked)
            throw InventoryOperationException.Conflict("Số đếm thấp hơn hàng đang giữ cho đơn và hàng đang khóa. Xử lý phân bổ/khóa hàng rồi chốt lại số kiểm kê.");
    }

    public static void ValidateSnapshot(int balanceBefore, int balanceNow, int batchBefore, int batchNow,
        decimal physicalBefore, decimal physicalNow)
    {
        if (balanceBefore != balanceNow || batchBefore != batchNow || physicalBefore != physicalNow)
            throw InventoryOperationException.Conflict("Tồn kho đã thay đổi sau mốc kiểm kê. Chốt lại số hệ thống và kiểm đếm lại trước khi gửi/duyệt.");
    }
}
