using System.Text.Json;
using FSCM.Application.Features.WarehouseConfiguration;
using Microsoft.Extensions.Logging;

namespace FSCM.Application.Features.Identity;

public sealed record PasswordSecurityPolicy
{
    public const string Key = "auth.password_security";
    public int MaxFailedAttempts { get; init; } = 5;
    public int LockoutMinutes { get; init; } = 15;
    public bool NotifyFailedPassword { get; init; } = true;
    public bool NotifyAccountLocked { get; init; } = true;

    public static PasswordSecurityPolicy Parse(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object || value.EnumerateObject().Count() != 4 ||
            !value.TryGetProperty("maxFailedAttempts", out var attempts) || !attempts.TryGetInt32Safe(out var count) || count is < 1 or > 20 ||
            !value.TryGetProperty("lockoutMinutes", out var duration) || !duration.TryGetInt32Safe(out var minutes) || minutes is < 1 or > 1440 ||
            !value.TryGetProperty("notifyFailedPassword", out var failed) || failed.ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
            !value.TryGetProperty("notifyAccountLocked", out var locked) || locked.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw WarehouseConfigurationOperationException.Validation(
                "Cấu hình mật khẩu cần số lần sai tối đa 1–20, thời gian khóa 1–1440 phút và hai tùy chọn email dạng boolean.");
        return new() { MaxFailedAttempts = count, LockoutMinutes = minutes,
            NotifyFailedPassword = failed.GetBoolean(), NotifyAccountLocked = locked.GetBoolean() };
    }
}

internal static class PasswordSecurityJson
{
    public static bool TryGetInt32Safe(this JsonElement value, out int number)
    {
        number = 0;
        return value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out number);
    }
}

public sealed record PasswordSecurityEmail(string RecipientEmail, string RecipientName, int FailedAttempts,
    int MaxFailedAttempts, int LockoutMinutes, DateTimeOffset OccurredAt, DateTimeOffset? LockedUntil);

public sealed class PasswordSecurityService(IWarehouseConfigurationStore store,
    ITransactionalEmailSender emailSender, ILogger<PasswordSecurityService> logger)
{
    public async Task<PasswordSecurityPolicy> ReadAsync(CancellationToken ct)
    {
        var row = await store.FindCurrentConfigurationAsync(PasswordSecurityPolicy.Key, ct);
        if (row is null) return new();
        using var document = JsonDocument.Parse(row.ConfigValue);
        return PasswordSecurityPolicy.Parse(document.RootElement);
    }

    public async Task NotifyAsync(PasswordSecurityEmail email, PasswordSecurityPolicy policy, CancellationToken ct)
    {
        if (email.LockedUntil is not null ? !policy.NotifyAccountLocked : !policy.NotifyFailedPassword) return;
        try { await emailSender.SendPasswordSecurityAsync(email, ct); }
        catch (Exception exception) when (!ct.IsCancellationRequested)
        {
            // The credential change is already committed. Provider failure must not undo the lockout.
            logger.LogWarning(exception, "Password security email could not be delivered.");
        }
    }
}
