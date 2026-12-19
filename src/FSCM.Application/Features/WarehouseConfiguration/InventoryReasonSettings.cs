using System.Text.Json;
using FSCM.Application.Features.InventoryLocks;

namespace FSCM.Application.Features.WarehouseConfiguration;

public sealed record StockLockReasonOption(string Code, string Label, bool Enabled, bool Archived = false);

/// <summary>Lý do dạng nhãn có công tắc dùng/không dùng (hủy hàng, sản xuất bù). Phiếu cũ lưu nguyên chữ nên xóa dòng không mất lịch sử.</summary>
public sealed record ReasonSetting(string Label, bool Enabled);

internal static class ReasonSettingParser
{
    /// <summary>Nhận chuỗi (định dạng cũ, coi như đang dùng) hoặc {label, enabled}.</summary>
    internal static ReasonSetting[] Parse(JsonElement value, int max, Func<WarehouseConfigurationOperationException> invalid, bool reserveOther = true)
    {
        if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() > max) throw invalid();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var reasons = new List<ReasonSetting>();
        foreach (var row in value.EnumerateArray())
        {
            string? label;
            var enabled = true;
            if (row.ValueKind == JsonValueKind.String) label = row.GetString();
            else if (row.ValueKind == JsonValueKind.Object &&
                     row.TryGetProperty("label", out var labelValue) && labelValue.ValueKind == JsonValueKind.String &&
                     row.TryGetProperty("enabled", out var flag) && flag.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                label = labelValue.GetString();
                enabled = flag.GetBoolean();
            }
            else throw invalid();
            label = label!.Trim();
            if (label.Length is < 1 or > 100 || label.Any(char.IsControl) ||
                (reserveOther && (label.Equals("Khác", StringComparison.OrdinalIgnoreCase) ||
                                  label.Equals("other", StringComparison.OrdinalIgnoreCase))) || !seen.Add(label))
                throw invalid();
            reasons.Add(new(label, enabled));
        }
        return reasons.ToArray();
    }
}

public sealed class InventoryReasonSettings(IWarehouseConfigurationStore store)
{
    public const string LockKey = "inventory.lock_reasons";
    public const string DisposalKey = "inventory.disposal_reasons";
    private const int MaxLockReasons = 50;

    private static readonly StockLockReasonOption OtherLockReason = new(InventoryLockReasons.Other, "Khác", true);
    private static readonly StockLockReasonOption[] DefaultLockReasons =
    [
        new(InventoryLockReasons.Expired, "Hết hạn sử dụng", true),
        new(InventoryLockReasons.Damaged, "Hàng bị hư hỏng", true),
        new(InventoryLockReasons.QualityHold, "Chờ kiểm tra chất lượng", true),
        new(InventoryLockReasons.Recall, "Thu hồi hàng", true),
        OtherLockReason
    ];
    private static readonly string[] DefaultDisposalReasons =
        ["Hết hạn", "Hư hỏng", "Không đạt chất lượng", "Thu hồi"];

    public async Task<IReadOnlyList<StockLockReasonOption>> LockReasonsAsync(CancellationToken ct)
    {
        var configuration = await store.FindCurrentConfigurationAsync(LockKey, ct);
        if (configuration is null) return DefaultLockReasons;
        using var document = JsonDocument.Parse(configuration.ConfigValue);
        return ParseLockReasons(document.RootElement);
    }

    /// <summary>Lý do đang dùng, cho form lập phiếu hủy.</summary>
    public async Task<IReadOnlyList<string>> DisposalReasonsAsync(CancellationToken ct) =>
        [.. (await DisposalReasonSettingsAsync(ct)).Where(reason => reason.Enabled).Select(reason => reason.Label)];

    /// <summary>Toàn bộ lý do kèm công tắc, cho trang cấu hình.</summary>
    public async Task<IReadOnlyList<ReasonSetting>> DisposalReasonSettingsAsync(CancellationToken ct)
    {
        var configuration = await store.FindCurrentConfigurationAsync(DisposalKey, ct);
        if (configuration is null) return [.. DefaultDisposalReasons.Select(label => new ReasonSetting(label, true))];
        using var document = JsonDocument.Parse(configuration.ConfigValue);
        return ParseDisposalReasons(document.RootElement);
    }

    internal static StockLockReasonOption[] ParseLockReasons(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() < InventoryLockReasons.All.Count ||
            value.GetArrayLength() > MaxLockReasons)
            throw InvalidLockReasons();

        var codes = new HashSet<string>(StringComparer.Ordinal);
        var labels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var reasons = new List<StockLockReasonOption>();
        foreach (var row in value.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object ||
                !row.TryGetProperty("code", out var codeValue) || codeValue.ValueKind != JsonValueKind.String ||
                !row.TryGetProperty("label", out var labelValue) || labelValue.ValueKind != JsonValueKind.String ||
                !row.TryGetProperty("enabled", out var enabled) || enabled.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                throw InvalidLockReasons();
            // Lý do (kể cả mặc định, trừ Khác) bị xóa được giữ lại ở dạng archived để khóa cũ vẫn hiện đúng tên; archived luôn không chọn được.
            var archived = row.TryGetProperty("archived", out var archivedValue) && archivedValue.ValueKind == JsonValueKind.True;
            var code = codeValue.GetString()!;
            var label = labelValue.GetString()!.Trim();
            if (!(InventoryLockReasons.All.Contains(code) || InventoryLockReasons.IsCustom(code)) ||
                (archived && code == InventoryLockReasons.Other) ||
                !codes.Add(code) || label.Length is < 1 or > 100 ||
                label.Any(char.IsControl) || (!archived && !labels.Add(label)))
                throw InvalidLockReasons();
            reasons.Add(code == InventoryLockReasons.Other ? OtherLockReason
                : new(code, label, enabled.GetBoolean() && !archived, archived));
        }
        // Built-in codes must stay listed (disabled or archived) so locks created by the system keep a label.
        if (!InventoryLockReasons.All.All(codes.Contains)) throw InvalidLockReasons();
        return reasons.ToArray();
    }

    internal static ReasonSetting[] ParseDisposalReasons(JsonElement value) =>
        ReasonSettingParser.Parse(value, 50, InvalidDisposalReasons);

    private static WarehouseConfigurationOperationException InvalidLockReasons() =>
        WarehouseConfigurationOperationException.Validation(
            "Giữ đủ các lý do mặc định, tối đa 50 lý do, mã lý do mới dạng Custom-xxxx và tên khác nhau (1–100 ký tự).");

    private static WarehouseConfigurationOperationException InvalidDisposalReasons() =>
        WarehouseConfigurationOperationException.Validation(
            "Nhập tối đa 50 lý do hủy khác nhau (1–100 ký tự). Mục Khác đã có sẵn.");
}
