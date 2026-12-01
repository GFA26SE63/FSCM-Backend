using System.Text.Json;
using FSCM.Application.Features.WarehouseConfiguration;
using Microsoft.Extensions.Logging;

namespace FSCM.Application.Features.Identity;

/// <summary>Bound from the <c>PasswordReset</c> configuration section.</summary>
public sealed class PasswordResetOptions
{
    public const string SectionName = "PasswordReset";

    /// <summary>
    /// Web Portal page that sets the new password; the token is appended as <c>token</c>.
    /// Required per environment; no reset email is sent while it is empty.
    /// </summary>
    public string ResetUrl { get; set; } = string.Empty;
}

/// <summary>Admin-configurable rules for password-reset requests (business configuration <see cref="Key"/>).</summary>
public sealed record PasswordResetPolicy
{
    public const string Key = "auth.password_reset";
    public const int MinResendCooldownSeconds = 30;
    public const int MaxResendCooldownSeconds = 3600;
    public const int MinLinkLifetimeMinutes = 5;
    public const int MaxLinkLifetimeMinutes = 1440;

    // Defaults apply only until Admin saves the configuration.
    public int ResendCooldownSeconds { get; init; } = 60;
    public int LinkLifetimeMinutes { get; init; } = 30;

    public static PasswordResetPolicy Parse(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object || value.EnumerateObject().Count() != 2 ||
            !TryReadInt(value, "resendCooldownSeconds", MinResendCooldownSeconds, MaxResendCooldownSeconds, out var seconds) ||
            !TryReadInt(value, "linkLifetimeMinutes", MinLinkLifetimeMinutes, MaxLinkLifetimeMinutes, out var minutes))
            throw WarehouseConfigurationOperationException.Validation(
                $"Cấu hình đặt lại mật khẩu cần đủ số nguyên: chờ gửi lại {MinResendCooldownSeconds}–{MaxResendCooldownSeconds} giây, hiệu lực liên kết {MinLinkLifetimeMinutes}–{MaxLinkLifetimeMinutes} phút.");
        return new PasswordResetPolicy { ResendCooldownSeconds = seconds, LinkLifetimeMinutes = minutes };
    }

    private static bool TryReadInt(JsonElement value, string name, int min, int max, out int number)
    {
        number = 0;
        return value.TryGetProperty(name, out var field) && field.ValueKind == JsonValueKind.Number &&
            field.TryGetInt32(out number) && number >= min && number <= max;
    }
}

public sealed class PasswordResetSettings(IWarehouseConfigurationStore store)
{
    public async Task<PasswordResetPolicy> ReadAsync(CancellationToken ct)
    {
        var row = await store.FindCurrentConfigurationAsync(PasswordResetPolicy.Key, ct);
        if (row is null) return new();
        using var document = JsonDocument.Parse(row.ConfigValue);
        return PasswordResetPolicy.Parse(document.RootElement);
    }
}

/// <summary>Issues a password-reset token and emails the Web Portal link that redeems it.</summary>
public sealed class PasswordResetService(
    IdentityService identityService,
    ITransactionalEmailSender emailSender,
    PasswordResetSettings settings,
    PasswordResetOptions options,
    ILogger<PasswordResetService> logger)
{
    /// <summary>
    /// Returns the raw token (shown in Development responses only) or null. Unknown accounts, Google
    /// accounts, requests inside the resend cooldown and delivery failures all look the same to the
    /// caller, so the response never reveals whether the email belongs to an account.
    /// </summary>
    public async Task<string?> RequestAsync(string email, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(options.ResetUrl))
        {
            logger.LogWarning("PasswordReset:ResetUrl is not configured; password reset email was not sent.");
            return null;
        }

        var policy = await settings.ReadAsync(cancellationToken);
        var ticket = await identityService.RequestPasswordResetAsync(
            email, TimeSpan.FromSeconds(policy.ResendCooldownSeconds),
            TimeSpan.FromMinutes(policy.LinkLifetimeMinutes), cancellationToken);
        if (ticket is null) return null;

        var separator = options.ResetUrl.Contains('?', StringComparison.Ordinal) ? '&' : '?';
        var link = $"{options.ResetUrl}{separator}token={Uri.EscapeDataString(ticket.RawToken)}";
        try
        {
            await emailSender.SendPasswordResetAsync(
                ticket.Email, ticket.FullName, link, ticket.LifetimeMinutes, cancellationToken);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(exception, "Password reset email could not be delivered.");
        }

        return ticket.RawToken;
    }
}
