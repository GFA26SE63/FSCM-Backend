using System.Text.Json;

namespace FSCM.Application.Features.WarehouseConfiguration;

/// <summary>Danh sách lý do tạo yêu cầu sản xuất bù thủ công, chỉnh trong cấu hình hệ thống. "Khác" luôn có sẵn.</summary>
public sealed class ReplenishmentReasonSettings(IWarehouseConfigurationStore store)
{
    public const string Key = "replenishment.reasons";
    public const string OtherReason = "Khác";
    private const int MaxReasons = 50;
    private static readonly string[] DefaultReasons = ["Thiếu hụt tồn kho", "Hàng hết hạn / cận hạn", "Hàng hỏng, lỗi"];

    public async Task<IReadOnlyList<string>> ReasonsAsync(CancellationToken ct)
    {
        var configuration = await store.FindCurrentConfigurationAsync(Key, ct);
        if (configuration is null) return DefaultReasons;
        using var document = JsonDocument.Parse(configuration.ConfigValue);
        return Parse(document.RootElement);
    }

    internal static string[] Parse(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() > MaxReasons) throw Invalid();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var reasons = new List<string>();
        foreach (var row in value.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.String) throw Invalid();
            var reason = row.GetString()!.Trim();
            if (reason.Length is < 1 or > 100 || reason.Any(char.IsControl) ||
                reason.Equals(OtherReason, StringComparison.OrdinalIgnoreCase) ||
                reason.Equals("other", StringComparison.OrdinalIgnoreCase) || !seen.Add(reason))
                throw Invalid();
            reasons.Add(reason);
        }
        return reasons.ToArray();
    }

    private static WarehouseConfigurationOperationException Invalid() =>
        WarehouseConfigurationOperationException.Validation(
            "Nhập tối đa 50 lý do sản xuất bù khác nhau (1–100 ký tự). Mục Khác đã có sẵn.");
}
