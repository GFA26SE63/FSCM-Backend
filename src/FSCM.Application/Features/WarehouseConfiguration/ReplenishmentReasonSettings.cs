using System.Text.Json;

namespace FSCM.Application.Features.WarehouseConfiguration;

/// <summary>Danh sách lý do tạo yêu cầu sản xuất bù thủ công, chỉnh trong cấu hình hệ thống. "Khác" luôn có sẵn.</summary>
public sealed class ReplenishmentReasonSettings(IWarehouseConfigurationStore store)
{
    public const string Key = "replenishment.reasons";
    public const string OtherReason = "Khác";
    private const int MaxReasons = 50;
    private static readonly string[] DefaultReasons = ["Thiếu hụt tồn kho", "Hàng hết hạn / cận hạn", "Hàng hỏng, lỗi"];

    /// <summary>Lý do đang dùng, cho form tạo yêu cầu.</summary>
    public async Task<IReadOnlyList<string>> ReasonsAsync(CancellationToken ct) =>
        [.. (await SettingsAsync(ct)).Where(reason => reason.Enabled).Select(reason => reason.Label)];

    /// <summary>Toàn bộ lý do kèm công tắc, cho trang cấu hình.</summary>
    public async Task<IReadOnlyList<ReasonSetting>> SettingsAsync(CancellationToken ct)
    {
        var configuration = await store.FindCurrentConfigurationAsync(Key, ct);
        if (configuration is null) return [.. DefaultReasons.Select(label => new ReasonSetting(label, true))];
        using var document = JsonDocument.Parse(configuration.ConfigValue);
        return Parse(document.RootElement);
    }

    internal static ReasonSetting[] Parse(JsonElement value) => ReasonSettingParser.Parse(value, MaxReasons, Invalid);

    private static WarehouseConfigurationOperationException Invalid() =>
        WarehouseConfigurationOperationException.Validation(
            "Nhập tối đa 50 lý do sản xuất bù khác nhau (1–100 ký tự). Mục Khác đã có sẵn.");
}
