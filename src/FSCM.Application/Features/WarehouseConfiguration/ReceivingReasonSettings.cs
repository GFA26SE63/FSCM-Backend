using System.Text.Json;

namespace FSCM.Application.Features.WarehouseConfiguration;

public sealed record ReceivingReasonLists(
    IReadOnlyList<ReasonSetting> QuarantineReasons,
    IReadOnlyList<ReasonSetting> QuarantineLocations,
    IReadOnlyList<ReasonSetting> DiscrepancyReasons,
    IReadOnlyList<ReasonSetting> ReturnDiscrepancyReasons);

/// <summary>
/// Danh mục chọn sẵn khi nhận hàng từ nhà máy và nhập trả. Lý do và vị trí cách ly dùng chung, lý do chênh lệch tách riêng.
/// Phiếu nhận lưu nguyên chữ nên tắt hoặc xóa một mục không làm mất giá trị đã dùng.
/// </summary>
public sealed class ReceivingReasonSettings(IWarehouseConfigurationStore store)
{
    public const string QuarantineReasonKey = "receiving.quarantine_reasons";
    public const string QuarantineLocationKey = "receiving.quarantine_locations";
    public const string DiscrepancyReasonKey = "receiving.discrepancy_reasons";
    public const string ReturnDiscrepancyReasonKey = "receiving.return_discrepancy_reasons";
    private const int MaxItems = 50;

    private static readonly string[] DefaultQuarantineReasons = ["Thùng rách hoặc móp", "Hàng hư hỏng", "Nghi ngờ chất lượng"];
    private static readonly string[] DefaultQuarantineLocations = ["Khu cách ly"];
    private static readonly string[] DefaultDiscrepancyReasons = ["Nhà máy giao thiếu", "Nhà máy giao dư", "Thùng hỏng cách ly"];
    private static readonly string[] DefaultReturnDiscrepancyReasons = ["Nhà bán lẻ chưa bàn giao đủ", "Thiếu trong quá trình thu hồi/vận chuyển"];

    /// <summary>Toàn bộ mục kèm công tắc, cho trang cấu hình.</summary>
    public async Task<ReceivingReasonLists> SettingsAsync(CancellationToken ct) => new(
        await ReadAsync(QuarantineReasonKey, DefaultQuarantineReasons, ct),
        await ReadAsync(QuarantineLocationKey, DefaultQuarantineLocations, ct),
        await ReadAsync(DiscrepancyReasonKey, DefaultDiscrepancyReasons, ct),
        await ReadAsync(ReturnDiscrepancyReasonKey, DefaultReturnDiscrepancyReasons, ct));

    /// <summary>Chỉ mục đang dùng, cho form nhận hàng.</summary>
    public async Task<ReceivingReasonLists> OptionsAsync(CancellationToken ct)
    {
        var all = await SettingsAsync(ct);
        return new(Enabled(all.QuarantineReasons), Enabled(all.QuarantineLocations), Enabled(all.DiscrepancyReasons),
            Enabled(all.ReturnDiscrepancyReasons));
    }

    /// <summary>Mục đang dùng cho form nhập trả; <c>DiscrepancyReasons</c> là lý do chênh lệch nhập trả.</summary>
    public async Task<ReceivingReasonLists> ReturnOptionsAsync(CancellationToken ct)
    {
        var options = await OptionsAsync(ct);
        return options with { DiscrepancyReasons = options.ReturnDiscrepancyReasons };
    }

    internal static ReasonSetting[] Parse(JsonElement value) => ReasonSettingParser.Parse(value, MaxItems, Invalid, reserveOther: false);

    private static ReasonSetting[] Enabled(IReadOnlyList<ReasonSetting> items) => [.. items.Where(item => item.Enabled)];

    private async Task<ReasonSetting[]> ReadAsync(string key, string[] defaults, CancellationToken ct)
    {
        var configuration = await store.FindCurrentConfigurationAsync(key, ct);
        if (configuration is null) return [.. defaults.Select(label => new ReasonSetting(label, true))];
        using var document = JsonDocument.Parse(configuration.ConfigValue);
        return Parse(document.RootElement);
    }

    private static WarehouseConfigurationOperationException Invalid() =>
        WarehouseConfigurationOperationException.Validation("Nhập tối đa 50 mục khác nhau (1–100 ký tự).");
}
