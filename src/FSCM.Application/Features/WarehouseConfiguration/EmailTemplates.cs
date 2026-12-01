using System.Net;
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
    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static readonly IReadOnlyDictionary<string, EmailTemplate> Defaults = new Dictionary<string, EmailTemplate>
    {
        [AccountCreatedKey] = new("Tài khoản FSCM của bạn đã được tạo", """
            Tài khoản FSCM đã được tạo

            Xin chào {{recipientName}},
            Hồ sơ cửa hàng {{retailerName}} (mã {{retailerCode}}) đã được phê duyệt và tài khoản đăng nhập của bạn đã được tạo.

            Vui lòng đăng nhập trên ứng dụng FSCM Mobile để xác minh tài khoản:
            1. Nhập số điện thoại {{phone}} và để trống mật khẩu.
            2. Ứng dụng sẽ gửi mã OTP tới email này. Nhập mã trong vòng 5 phút.
            3. Đặt mật khẩu mới cho các lần đăng nhập sau.

            Nếu bạn không đăng ký tài khoản này, vui lòng bỏ qua email.
            """),
        [OtpKey] = new("Mã OTP kích hoạt tài khoản FSCM", """
            Kích hoạt tài khoản FSCM

            Xin chào {{recipientName}},
            Mã OTP của bạn là: {{otp}}
            Mã có hiệu lực trong 5 phút và chỉ sử dụng được một lần.
            Nếu bạn không yêu cầu mã này, vui lòng bỏ qua email.
            """)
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
        var allowed = key == OtpKey
            ? new[] { "recipientName", "otp" }
            : new[] { "recipientName", "retailerName", "retailerCode", "phone" };
        foreach (var text in new[] { template.Subject, template.Body })
        {
            if (Placeholder().Matches(text).Any(match => !allowed.Contains(match.Groups[1].Value)) ||
                Placeholder().Replace(text, "").Contains("{{", StringComparison.Ordinal) ||
                Placeholder().Replace(text, "").Contains("}}", StringComparison.Ordinal))
                throw WarehouseConfigurationOperationException.Validation("Mẫu email chứa biến không được hỗ trợ hoặc sai cú pháp {{tenBien}}.");
        }
        var required = key == OtpKey ? "{{otp}}" : "{{phone}}";
        if (!template.Body.Contains(required, StringComparison.Ordinal))
            throw WarehouseConfigurationOperationException.Validation($"Nội dung email phải giữ biến {required}.");
        return template;
    }

    public static async Task<RenderedEmail> RenderAsync(IWarehouseConfigurationStore store, string key,
        IReadOnlyDictionary<string, string> values, CancellationToken ct)
    {
        var configuration = await store.FindCurrentConfigurationAsync(key, ct);
        var template = Defaults[key];
        if (configuration is not null)
        {
            using var document = JsonDocument.Parse(configuration.ConfigValue);
            template = ParseAndValidate(key, document.RootElement);
        }
        // One pass: user data resembling a placeholder must never be evaluated again.
        string Replace(string text) => Placeholder().Replace(text, match => values[match.Groups[1].Value]);
        var subject = Replace(template.Subject);
        subject = string.Concat(subject.Select(c => char.IsControl(c) ? ' ' : c));
        var body = WebUtility.HtmlEncode(Replace(template.Body)).Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", "<br />");
        return new(subject, $"<div style=\"font-family:Arial,sans-serif;max-width:560px;margin:auto\">{body}</div>");
    }

    [GeneratedRegex(@"\{\{([A-Za-z][A-Za-z0-9]*)\}\}")]
    private static partial Regex Placeholder();
}
