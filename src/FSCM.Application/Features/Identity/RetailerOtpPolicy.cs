using System.Text.Json;
using FSCM.Application.Features.WarehouseConfiguration;

namespace FSCM.Application.Features.Identity;

public sealed record RetailerOtpPolicy
{
    public const string Key = "auth.retailer_otp";
    public int CodeLength { get; init; } = 6;
    public int LifetimeMinutes { get; init; } = 5;
    public int MaxFailedAttempts { get; init; } = 5;
    public int ResendCooldownSeconds { get; init; } = 60;
    public int AccountRequestsPerHour { get; init; } = 5;
    public int IpRequestsPerHour { get; init; } = 20;
    public int SetupTokenLifetimeMinutes { get; init; } = 10;

    public static RetailerOtpPolicy Parse(JsonElement value)
    {
        var ranges = new Dictionary<string, (int Min, int Max)>
        {
            ["codeLength"] = (6, 8), ["lifetimeMinutes"] = (1, 15),
            ["maxFailedAttempts"] = (1, 10), ["resendCooldownSeconds"] = (30, 300),
            ["accountRequestsPerHour"] = (1, 20), ["ipRequestsPerHour"] = (1, 100),
            ["setupTokenLifetimeMinutes"] = (5, 30)
        };
        if (value.ValueKind != JsonValueKind.Object || value.EnumerateObject().Count() != ranges.Count ||
            ranges.Any(pair => !value.TryGetProperty(pair.Key, out var field) ||
                field.ValueKind != JsonValueKind.Number || !field.TryGetInt32(out var number) || number < pair.Value.Min || number > pair.Value.Max))
            throw WarehouseConfigurationOperationException.Validation(
                "Cấu hình OTP cần đủ số nguyên: độ dài 6–8, hạn 1–15 phút, số lần sai 1–10, gửi lại 30–300 giây, gửi/tài khoản/giờ 1–20, gửi/IP/giờ 1–100, hạn đặt mật khẩu 5–30 phút.");
        return value.Deserialize<RetailerOtpPolicy>(EmailTemplates.JsonOptions)!;
    }

    // Old challenges predate configuration and retain the original policy.
    public static RetailerOtpPolicy FromSnapshot(string json)
    {
        if (json == "{}") return new();
        using var document = JsonDocument.Parse(json);
        return Parse(document.RootElement);
    }

    public string Snapshot() => JsonSerializer.Serialize(this, EmailTemplates.JsonOptions);
}

public sealed class RetailerOtpSettings(IWarehouseConfigurationStore store)
{
    public async Task<RetailerOtpPolicy> ReadAsync(CancellationToken ct)
    {
        var row = await store.FindCurrentConfigurationAsync(RetailerOtpPolicy.Key, ct);
        if (row is null) return new();
        using var document = JsonDocument.Parse(row.ConfigValue);
        return RetailerOtpPolicy.Parse(document.RootElement);
    }
}
