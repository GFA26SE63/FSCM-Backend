namespace FSCM.Domain.Entities;

/// <summary>Yêu cầu sản xuất bù cho một ca giao bù/đổi hàng khi kho không đủ tồn SKU.</summary>
public sealed class ReplenishmentRequest
{
    public Guid Id { get; set; }
    public string Code { get; set; } = string.Empty;
    /// <summary>Null khi tạo thủ công, không gắn với khiếu nại.</summary>
    public Guid? ReplacementCaseId { get; set; }
    /// <summary>Claim (từ ca giao bù) hoặc Manual (tạo thủ công).</summary>
    public string Source { get; set; } = "Claim";
    /// <summary>Lý do khi tạo thủ công, lấy từ danh sách trong cấu hình hệ thống hoặc "Khác".</summary>
    public string? Reason { get; set; }
    public Guid WarehouseId { get; set; }
    public Guid ProductId { get; set; }
    /// <summary>Số thùng cần sản xuất bù.</summary>
    public decimal Quantity { get; set; }
    public string Status { get; set; } = "Pending";
    public string? Note { get; set; }
    public Guid RequestedByUserId { get; set; }
    public Guid? ReviewedByUserId { get; set; }
    public DateTimeOffset? ReviewedAt { get; set; }
    public string? ReviewNote { get; set; }
    /// <summary>BID nhà máy báo khi hoàn tất sản xuất; hàng vẫn vào kho theo luồng PXN/PNK thường.</summary>
    public string? FactoryBatchCode { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public int Version { get; set; } = 1;
}
