using System.Text.Json;

namespace FSCM.Application.Features.WarehouseConfiguration;

public sealed record WarehouseResult(
    Guid Id,
    string Code,
    string Name,
    Guid RegionId,
    string? Address,
    decimal Latitude,
    decimal Longitude,
    string? ProviderPlaceId,
    int MinimumStockThresholdCartons,
    IReadOnlyCollection<WarehouseKeeperResult> Keepers,
    bool IsActive,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt)
{
    public string? RegionName { get; init; }
}

public sealed record WarehouseKeeperResult(
    Guid UserId,
    string FullName,
    string Email);

public sealed record SaveWarehouseData(
    string Code,
    string Name,
    Guid RegionId,
    string Address,
    decimal Latitude,
    decimal Longitude,
    string? ProviderPlaceId,
    int MinimumStockThresholdCartons);

public sealed record TransitTimeRuleData(
    int MinDistanceMeters,
    int MaxDistanceMeters,
    int HandlingMinutes,
    int TransitMinutes,
    decimal EstimatedTransportCost,
    int MaxServingDistanceMeters);

public sealed record TransitTimeRuleResult(
    Guid Id,
    Guid WarehouseId,
    int MinDistanceMeters,
    int MaxDistanceMeters,
    int HandlingMinutes,
    int TransitMinutes,
    decimal EstimatedTransportCost,
    int MaxServingDistanceMeters,
    int Version,
    DateTimeOffset EffectiveFrom,
    DateTimeOffset? EffectiveTo,
    bool IsActive,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record MlorResult(
    Guid Id,
    Guid RetailerId,
    string RetailerCode,
    string RetailerName,
    Guid? ProductCategoryId,
    string? CategoryCode,
    string? CategoryName,
    Guid? ProductId,
    string? ProductSku,
    string? ProductName,
    decimal MinimumLifeRatio,
    int? MinimumLifeHours,
    int Version,
    Guid UpdatedByUserId,
    DateTimeOffset EffectiveFrom,
    DateTimeOffset? EffectiveTo,
    bool IsActive);

public sealed record ConfigurationResult(
    Guid Id,
    string Key,
    JsonElement Value,
    string Description,
    string ValueType,
    int Version,
    bool IsActive,
    Guid? UpdatedByUserId,
    DateTimeOffset EffectiveFrom);

public sealed record BusinessConfigurationDefinition(string ValueType, string Description);

public sealed record ConfigurationValueData(string Key, string RawJsonValue);

public static class BusinessConfigurationKeys
{
    public const string ProductionHolidays = "production.holidays";
    public const string RetailerCreditTermDays = "retailer.credit_term_days";
    public const string DisabledCreditTermDays = "retailer.disabled_credit_term_days";
    public const string DisabledProductionHolidays = "production.disabled_holidays";
    public const string AllocationWeights = "allocation.weights";
    public const string ServiceRadiusMeters = "allocation.service_radius_meters";
    public const string RegionalMinimumStockCartons = "replenishment.regional_minimum_stock_cartons";
    public const string DefaultMlorRatio = "mlor.default_ratio";
    public const string OrderBufferStockCartons = "order.buffer_stock_cartons";
    public const string OrderStepCartons = "order.order_step_cartons";
    public const string ComplaintMaxEvidenceImages = "complaint.max_evidence_images";
    public const int DefaultComplaintMaxEvidenceImages = 5;
    public const string OrderCompletionGraceDays = "order.completion_grace_days";
    public const string EtaSchedule = "eta.schedule";
    public const string SalesKpi = "reporting.sales_kpi";
    public const string DemoFastScanEnabled = "demo.fast_scan_enabled";
    public const string PayOsLinkLifetimeMinutes = "payment.payos_link_lifetime_minutes";
    public const string QuoteResponseWindowMinutes = "quote.response_window_minutes";
    public const int DefaultQuoteResponseWindowMinutes = 1440;
    public const int MaxQuoteResponseWindowMinutes = 43200;
    public const int MaxPayOsLinkLifetimeMinutes = 10080;

    public static readonly IReadOnlyDictionary<string, BusinessConfigurationDefinition> Supported =
        new Dictionary<string, BusinessConfigurationDefinition>(StringComparer.Ordinal)
        {
            [FSCM.Application.Features.DeliveryWaves.DeliveryPreparationSettings.Key] = new("object", "Tự động chuẩn bị DO: thời gian chuẩn bị trước ngày giao và chu kỳ thử lại"),
            [FSCM.Application.Features.Identity.PasswordSecurityPolicy.Key] = new("object", "Quy tắc nhập sai mật khẩu và khóa tài khoản"),
            [EmailTemplates.FailedPasswordKey] = new("object", "Email cảnh báo nhập sai mật khẩu"),
            [EmailTemplates.AccountLockedKey] = new("object", "Email thông báo khóa tài khoản"),
            [FSCM.Application.Features.Identity.RetailerOtpPolicy.Key] = new("object", "Quy tắc xác thực OTP nhà bán lẻ"),
            [EmailTemplates.AccountCreatedKey] = new("object", "Email thông báo tạo tài khoản nhà bán lẻ"),
            [EmailTemplates.OtpKey] = new("object", "Email mã OTP kích hoạt tài khoản"),
            [EmailTemplates.PasswordResetKey] = new("object", "Email đặt lại mật khẩu"),
            [FSCM.Application.Features.Identity.PasswordResetPolicy.Key] = new("object", "Quy tắc gửi email đặt lại mật khẩu"),
            [BackgroundJobSettings.AllocationRecoveryKey] = new("object", "Tự động phục hồi phân bổ bị gián đoạn"),
            [BackgroundJobSettings.ProductionPlanningKey] = new("object", "Tự động lập kế hoạch sản xuất theo năm tài chính và mốc chốt sổ"),
            [ProductionHolidays] = new("array", "Ngày nghỉ sản xuất"),
            [DisabledProductionHolidays] = new("array", "Ngày nghỉ sản xuất đã tắt"),
            [DisabledCreditTermDays] = new("array", "Kỳ hạn công nợ đã tắt"),
            [BackgroundJobSettings.DateTrackerKey] = new("object", "Lịch kiểm tra hạn sử dụng lô hàng"),
            [BackgroundJobSettings.InventoryOutboxKey] = new("object", "Xử lý thông báo lô hết hạn"),
            [BackgroundJobSettings.OrderDeadlineKey] = new("object", "Kiểm tra hạn báo giá và thanh toán trả trước"),
            [RetailerCreditTermDays] = new("array", "Danh sách số ngày kỳ hạn công nợ được phép cấp cho nhà bán lẻ"),
            [FSCM.Application.Features.Retailers.RetailerTypeSettings.Key] = new("array", "Danh sách loại mô hình nhà bán lẻ"),
            [InventoryReasonSettings.LockKey] = new("array", "Danh sách lý do khóa hàng thủ công"),
            [InventoryReasonSettings.DisposalKey] = new("array", "Danh sách lý do lập phiếu hủy hàng"),
            [ReceivingReasonSettings.QuarantineReasonKey] = new("array", "Danh sách lý do cách ly khi nhận hàng từ nhà máy"),
            [ReceivingReasonSettings.QuarantineLocationKey] = new("array", "Danh sách vị trí cách ly khi nhận hàng từ nhà máy"),
            [ReceivingReasonSettings.DiscrepancyReasonKey] = new("array", "Danh sách lý do chênh lệch khi nhận hàng từ nhà máy"),
            [ReceivingReasonSettings.ReturnDiscrepancyReasonKey] = new("array", "Danh sách lý do chênh lệch khi nhập trả"),
            [ReplenishmentReasonSettings.Key] = new("array", "Danh sách lý do tạo yêu cầu sản xuất bù hàng thủ công"),
            [FSCM.Application.Features.AllocationRuns.PurchaseOrderCutoffs.ConfigurationKey] = new("array", "Các giờ chốt phân bổ đơn hàng theo giờ Việt Nam"),
            [AllocationWeights] = new("object", "Trọng số chấm điểm phân bổ theo hạn sử dụng, khoảng cách và độ phủ"),
            [ServiceRadiusMeters] = new("integer", "Bán kính phục vụ tối đa mặc định, tính bằng mét"),
            [DefaultMlorRatio] = new("decimal", "Tỷ lệ hạn sử dụng còn lại tối thiểu mặc định"),
            [EtaSchedule] = new("object", "Lịch ngày chạy đợt: khuyến nghị gửi đơn, nhắc duyệt đơn, giờ chốt, nhắc duyệt phương án, hạn duyệt, thời gian soạn, đệm và mốc xuất"),
            [SalesKpi] = new("object", "Mục tiêu và trọng số KPI Sales theo kỳ báo cáo"),
            [OrderBufferStockCartons] = new("integer", "Số thùng tồn kho đệm không dùng để phân bổ đơn hàng"),
            [ComplaintMaxEvidenceImages] = new("integer", "Số ảnh bằng chứng tối đa cho mỗi khiếu nại và mỗi lần kiểm hàng khi nhận"),
            [OrderStepCartons] = new("integer", "Bước số lượng thùng hợp lệ khi tạo đơn hàng"),
            [OrderCompletionGraceDays] = new("integer", "Số ngày chờ không phát sinh khiếu nại sau khi giao trước khi hoàn tất đơn và cộng điểm"),
            [PayOsLinkLifetimeMinutes] = new("integer", "Thời hạn link/QR thanh toán PayOS tính bằng phút; 0 là không đặt hạn"),
            [QuoteResponseWindowMinutes] = new("integer", "Thời gian chờ nhà bán lẻ phản hồi báo giá mới, tính bằng phút"),
            [DemoFastScanEnabled] = new("boolean","Hiện nút Quét nhanh (demo) ở màn nhập kho, xuất kho và màn nhận hàng của nhà bán lẻ")
        };
}
