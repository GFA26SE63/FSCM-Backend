using System.Text.Json;
using FSCM.Application.Features.InventoryLocks;

namespace FSCM.Application.Features.WarehouseConfiguration;

public sealed record StockLockReasonOption(string Code, string Label, bool Enabled);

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

    public async Task<IReadOnlyList<string>> DisposalReasonsAsync(CancellationToken ct)
    {
        var configuration = await store.FindCurrentConfigurationAsync(DisposalKey, ct);
        if (configuration is null) return DefaultDisposalReasons;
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
            var code = codeValue.GetString()!;
            var label = labelValue.GetString()!.Trim();
            if (!(InventoryLockReasons.All.Contains(code) || InventoryLockReasons.IsCustom(code)) ||
                !codes.Add(code) || label.Length is < 1 or > 100 ||
                label.Any(char.IsControl) || !labels.Add(label))
                throw InvalidLockReasons();
            reasons.Add(code == InventoryLockReasons.Other ? OtherLockReason : new(code, label, enabled.GetBoolean()));
        }
        // Built-in codes must stay listed (they may be disabled) so locks created by the system keep a label.
        if (!InventoryLockReasons.All.All(codes.Contains)) throw InvalidLockReasons();
        return reasons.ToArray();
    }

    internal static string[] ParseDisposalReasons(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() > 50)
            throw InvalidDisposalReasons();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var reasons = new List<string>();
        foreach (var row in value.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.String) throw InvalidDisposalReasons();
            var reason = row.GetString()!.Trim();
            if (reason.Length is < 1 or > 100 || reason.Any(char.IsControl) ||
                reason.Equals("Khác", StringComparison.OrdinalIgnoreCase) ||
                reason.Equals("other", StringComparison.OrdinalIgnoreCase) || !seen.Add(reason))
                throw InvalidDisposalReasons();
            reasons.Add(reason);
        }
        return reasons.ToArray();
    }

    private static WarehouseConfigurationOperationException InvalidLockReasons() =>
        WarehouseConfigurationOperationException.Validation(
            "Giữ đủ các lý do mặc định, tối đa 50 lý do, mã lý do mới dạng Custom-xxxx và tên khác nhau (1–100 ký tự).");

    private static WarehouseConfigurationOperationException InvalidDisposalReasons() =>
        WarehouseConfigurationOperationException.Validation(
            "Nhập tối đa 50 lý do hủy khác nhau (1–100 ký tự). Mục Khác đã có sẵn.");
}
