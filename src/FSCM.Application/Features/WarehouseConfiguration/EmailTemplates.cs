using System.Net;
using System.Globalization;
using FSCM.Application.Features.Identity;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FSCM.Application.Features.WarehouseConfiguration;

public sealed record EmailTemplate(string Subject, string Body);
public sealed record RenderedEmail(string Subject, string HtmlContent);

/// <summary>Plain-text templates. HTML and all replacement values are encoded before delivery.</summary>
public static partial class EmailTemplates
{
    public const string AccountCreatedKey = "email.retailer_account_created";
    public const string OtpKey = "email.retailer_activation_otp";
    public const string PasswordResetKey = "email.password_reset";
    public const string FailedPasswordKey = "email.failed_password";
    public const string AccountLockedKey = "email.account_locked";
    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static readonly IReadOnlyDictionary<string, EmailTemplate> Defaults = new Dictionary<string, EmailTemplate>
    {
        [FailedPasswordKey] = new("Cảnh báo nhập sai mật khẩu FSCM", """
            Xin chào {{recipientName}},
            Có lần nhập sai mật khẩu cho tài khoản FSCM của bạn lúc {{occurredAt}}.
            Đã nhập sai {{failedAttempts}}/{{maxFailedAttempts}} lần; còn {{remainingAttempts}} lần trước khi khóa {{lockoutMinutes}} phút.
            Nếu không phải bạn thực hiện, vui lòng đặt lại mật khẩu hoặc liên hệ quản trị viên.
            """),
        [AccountLockedKey] = new("Tài khoản FSCM tạm thời bị khóa", """
            Xin chào {{recipientName}},
            Tài khoản FSCM của bạn bị khóa sau {{failedAttempts}} lần nhập sai mật khẩu lúc {{occurredAt}}.
            Thời gian khóa {{lockoutMinutes}} phút, đến {{lockedUntil}}.
            Nếu không phải bạn thực hiện, vui lòng đặt lại mật khẩu hoặc liên hệ quản trị viên.
            """),
        [AccountCreatedKey] = new("Tài khoản FSCM của bạn đã được tạo", """
            Tài khoản FSCM đã được tạo

            Xin chào {{recipientName}},
            Hồ sơ cửa hàng {{retailerName}} (mã {{retailerCode}}) đã được phê duyệt và tài khoản đăng nhập của bạn đã được tạo.

            Vui lòng đăng nhập trên ứng dụng FSCM Mobile để xác minh tài khoản:
            1. Nhập số điện thoại {{phone}} và để trống mật khẩu.
            2. Ứng dụng sẽ gửi mã OTP tới email này. Nhập mã trong vòng {{otpLifetimeMinutes}} phút.
            3. Đặt mật khẩu mới cho các lần đăng nhập sau.

            Nếu bạn không đăng ký tài khoản này, vui lòng bỏ qua email.
            """),
        [OtpKey] = new("Mã OTP kích hoạt tài khoản FSCM", """
            Kích hoạt tài khoản FSCM

            Xin chào {{recipientName}},
            Mã OTP của bạn là: {{otp}}
            Mã có hiệu lực trong {{otpLifetimeMinutes}} phút và chỉ sử dụng được một lần.
            Nếu bạn không yêu cầu mã này, vui lòng bỏ qua email.
            """),
        [PasswordResetKey] = new("Đặt lại mật khẩu tài khoản FSCM", """
            Đặt lại mật khẩu FSCM

            Xin chào {{recipientName}},
            Chúng tôi nhận được yêu cầu đặt lại mật khẩu cho tài khoản FSCM của bạn.
            Mở liên kết sau để đặt mật khẩu mới: {{resetLink}}
            Liên kết có hiệu lực trong {{resetLifetimeMinutes}} phút và chỉ sử dụng được một lần.
            Nếu bạn không yêu cầu đặt lại mật khẩu, vui lòng bỏ qua email này; mật khẩu hiện tại vẫn giữ nguyên.
            """)
    };

    private static readonly string[] OtpPolicyVariables =
        ["otpLifetimeMinutes", "otpCodeLength", "otpMaxFailedAttempts", "otpResendCooldownSeconds"];

    // Variables each template may use and the one it must keep.
    private static readonly IReadOnlyDictionary<string, (string[] Allowed, string Required)> Variables =
        new Dictionary<string, (string[] Allowed, string Required)>
        {
            [FailedPasswordKey] = (["recipientName", "occurredAt", "failedAttempts", "maxFailedAttempts", "remainingAttempts", "lockoutMinutes"], "{{failedAttempts}}"),
            [AccountLockedKey] = (["recipientName", "occurredAt", "failedAttempts", "maxFailedAttempts", "remainingAttempts", "lockoutMinutes", "lockedUntil"], "{{lockedUntil}}"),
            [AccountCreatedKey] = ([.. new[] { "recipientName", "retailerName", "retailerCode", "phone" }, .. OtpPolicyVariables], "{{phone}}"),
            [OtpKey] = ([.. new[] { "recipientName", "otp" }, .. OtpPolicyVariables], "{{otp}}"),
            [PasswordResetKey] = (["recipientName", "resetLink", "resetLifetimeMinutes"], "{{resetLink}}")
        };

    public static EmailTemplate ParseAndValidate(string key, JsonElement value)
    {
        if (!Defaults.ContainsKey(key) || value.ValueKind != JsonValueKind.Object ||
            value.EnumerateObject().Count() != 2 ||
            !value.TryGetProperty("subject", out var subject) || subject.ValueKind != JsonValueKind.String ||
            !value.TryGetProperty("body", out var body) || body.ValueKind != JsonValueKind.String)
            throw WarehouseConfigurationOperationException.Validation("Mẫu email phải gồm subject và body dạng văn bản.");
        var template = new EmailTemplate(subject.GetString()!, body.GetString()!);
        if (string.IsNullOrWhiteSpace(template.Subject) || template.Subject.Length > 200 ||
            template.Subject.Any(char.IsControl) || string.IsNullOrWhiteSpace(template.Body) || template.Body.Length > 10000 ||
            template.Body.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t')))
            throw WarehouseConfigurationOperationException.Validation("Tiêu đề email từ 1–200 ký tự, không xuống dòng; nội dung từ 1–10000 ký tự.");
        var (allowed, required) = Variables[key];
        foreach (var text in new[] { template.Subject, template.Body })
        {
            if (Placeholder().Matches(text).Any(match => !allowed.Contains(match.Groups[1].Value)) ||
                Placeholder().Replace(text, "").Contains("{{", StringComparison.Ordinal) ||
                Placeholder().Replace(text, "").Contains("}}", StringComparison.Ordinal))
                throw WarehouseConfigurationOperationException.Validation("Mẫu email chứa biến không được hỗ trợ hoặc sai cú pháp {{tenBien}}.");
        }
        if (!template.Body.Contains(required, StringComparison.Ordinal))
            throw WarehouseConfigurationOperationException.Validation($"Nội dung email phải giữ biến {required}.");
        return UpgradeLegacy(key, template);
    }

    private static EmailTemplate UpgradeLegacy(string key, EmailTemplate template)
    {
        var legacyBody = Defaults[key].Body.Replace("{{otpLifetimeMinutes}}", "5");
        return template.Body == legacyBody ? template with { Body = Defaults[key].Body } : template;
    }

    public static async Task<RenderedEmail> RenderAsync(IWarehouseConfigurationStore store, string key,
        IReadOnlyDictionary<string, string> values, CancellationToken ct, RetailerOtpPolicy? policy = null)
    {
        var configuration = await store.FindCurrentConfigurationAsync(key, ct);
        var template = Defaults[key];
        if (configuration is not null)
        {
            using var document = JsonDocument.Parse(configuration.ConfigValue);
            template = ParseAndValidate(key, document.RootElement);
        }
        if (key == PasswordResetKey) return RenderPasswordReset(template, values);
        if (key is FailedPasswordKey or AccountLockedKey)
        {
            string ReplaceSecurity(string text) => Placeholder().Replace(text, match => values[match.Groups[1].Value]);
            var securitySubject = string.Concat(ReplaceSecurity(template.Subject).Select(c => char.IsControl(c) ? ' ' : c));
            var securityBody = WebUtility.HtmlEncode(ReplaceSecurity(template.Body))
                .Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", "<br />");
            return new(securitySubject, $"<div style=\"font-family:Arial,sans-serif;max-width:560px;margin:auto\">{securityBody}</div>");
        }
        policy ??= await new RetailerOtpSettings(store).ReadAsync(ct);
        var replacements = new Dictionary<string, string>(values)
        {
            ["otpLifetimeMinutes"] = policy.LifetimeMinutes.ToString(CultureInfo.InvariantCulture),
            ["otpCodeLength"] = policy.CodeLength.ToString(CultureInfo.InvariantCulture),
            ["otpMaxFailedAttempts"] = policy.MaxFailedAttempts.ToString(CultureInfo.InvariantCulture),
            ["otpResendCooldownSeconds"] = policy.ResendCooldownSeconds.ToString(CultureInfo.InvariantCulture)
        };
        // One pass: user data resembling a placeholder must never be evaluated again.
        string Replace(string text) => Placeholder().Replace(text, match => replacements[match.Groups[1].Value]);
        var subject = Replace(template.Subject);
        subject = string.Concat(subject.Select(c => char.IsControl(c) ? ' ' : c));
        var textBody = Replace(template.Body) +
            $"\n\nQuy tắc OTP: {policy.CodeLength} chữ số; hiệu lực {policy.LifetimeMinutes} phút; tối đa {policy.MaxFailedAttempts} lần nhập sai; gửi lại sau {policy.ResendCooldownSeconds} giây. Mã chỉ dùng một lần; cần đặt mật khẩu để hoàn tất kích hoạt.";
        var body = WebUtility.HtmlEncode(textBody).Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", "<br />");
        return new(subject, $"<div style=\"font-family:Arial,sans-serif;max-width:560px;margin:auto\">{body}</div>");
    }

    // No OTP policy footer here; the reset link is made clickable after HTML encoding.
    private static RenderedEmail RenderPasswordReset(EmailTemplate template, IReadOnlyDictionary<string, string> values)
    {
        string Replace(string text) => Placeholder().Replace(text, match => values[match.Groups[1].Value]);
        var subject = string.Concat(Replace(template.Subject).Select(c => char.IsControl(c) ? ' ' : c));
        var link = WebUtility.HtmlEncode(values["resetLink"]);
        var body = WebUtility.HtmlEncode(Replace(template.Body)).Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", "<br />")
            .Replace(link, $"<a href=\"{link}\">{link}</a>", StringComparison.Ordinal);
        return new(subject, $"<div style=\"font-family:Arial,sans-serif;max-width:560px;margin:auto\">{body}</div>");
    }

    [GeneratedRegex(@"\{\{([A-Za-z][A-Za-z0-9]*)\}\}")]
    private static partial Regex Placeholder();
}
