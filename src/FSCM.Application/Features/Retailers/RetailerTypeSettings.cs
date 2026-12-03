using System.Text.Json;
using System.Text.RegularExpressions;
using FSCM.Application.Features.WarehouseConfiguration;

namespace FSCM.Application.Features.Retailers;

public sealed record RetailerModelOption(string Code, string Label, bool Enabled);

public static partial class RetailerTypeSettings
{
    public const string Key = "retailer.model_types";
    public static IReadOnlyList<RetailerModelOption> Defaults { get; } =
    [
        new(RetailerTypes.GroceryStore, "Tạp hóa", true),
        new(RetailerTypes.MiniSupermarket, "Siêu thị mini", true),
        new(RetailerTypes.ConvenienceStore, "Cửa hàng tiện lợi", true),
        new(RetailerTypes.MarketStall, "Sạp chợ", true)
    ];

    public static IReadOnlyList<RetailerModelOption> Parse(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() is < 1 or > 50)
            throw Invalid();
        var codes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var labels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var options = new List<RetailerModelOption>();
        foreach (var row in value.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object ||
                !row.TryGetProperty("code", out var codeValue) || codeValue.ValueKind != JsonValueKind.String ||
                !row.TryGetProperty("label", out var labelValue) || labelValue.ValueKind != JsonValueKind.String ||
                !row.TryGetProperty("enabled", out var enabled) || enabled.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                throw Invalid();
            var code = codeValue.GetString()!;
            var label = labelValue.GetString()!.Trim();
            if (!ModelCodePattern().IsMatch(code) || !codes.Add(code) || label.Length is < 1 or > 100 ||
                label.Any(char.IsControl) || !labels.Add(label))
                throw Invalid();
            options.Add(new(code, label, enabled.GetBoolean()));
        }
        if (!options.Any(option => option.Enabled)) throw Invalid();
        return options;
    }

    private static WarehouseConfigurationOperationException Invalid() =>
        WarehouseConfigurationOperationException.Validation(
            "Cần 1–50 mô hình có mã và tên riêng, tên tối đa 100 ký tự và ít nhất một mô hình được bật.");

    [GeneratedRegex(@"\A[A-Za-z][A-Za-z0-9_-]{0,29}\z", RegexOptions.CultureInvariant)]
    private static partial Regex ModelCodePattern();
}
