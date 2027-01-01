using FSCM.Application.Features.WarehouseConfiguration;
using FSCM.Application.Features.Identity;
using System.Net;
using System.Text.Json;
using static FSCM.UnitTests.WarehouseConfiguration.WarehouseFixture;
namespace FSCM.UnitTests.WarehouseConfiguration;

[Trait("ProductionMethod", "EmailTemplates.RenderAsync(IWarehouseConfigurationStore store, string key, IReadOnlyDictionary<string, string> values, CancellationToken ct, RetailerOtpPolicy? policy = null)")]
public sealed class EmailTemplateRenderTests
{
    private const string Open = "<div style=\"font-family:Arial,sans-serif;max-width:560px;margin:auto\">";
    private const string Footer = "<br /><br />Quy tắc OTP: 6 chữ số; hiệu lực 5 phút; tối đa 3 lần nhập sai; gửi lại sau 60 giây. Mã chỉ dùng một lần; cần đặt mật khẩu để hoàn tất kích hoạt.";
    private static readonly RetailerOtpPolicy Policy = new() { CodeLength = 6, LifetimeMinutes = 5, MaxFailedAttempts = 3, ResendCooldownSeconds = 60, AccountRequestsPerHour = 5, IpRequestsPerHour = 20, SetupTokenLifetimeMinutes = 10 };
    private static Dictionary<string, string> Values(string recipient = "Alice") => new() { ["recipientName"] = recipient, ["otp"] = "123456" };
    private static void Template(WarehouseFixture f, string subject = "Hi {{recipientName}}", string body = "Code {{otp}}", string key = EmailTemplates.OtpKey)
        => f.Store.Configurations.Add(new() { Id = Guid.Parse("b9000000-0000-0000-0000-000000000080"), ConfigKey = key, ConfigValue = JsonSerializer.Serialize(new { subject, body }), Description = "Template", ValueType = "object", Version = 1, IsActive = true, EffectiveFrom = DateTimeOffset.UnixEpoch });
    private static Task<RenderedEmail> Render(WarehouseFixture f, IReadOnlyDictionary<string, string>? values = null, string key = EmailTemplates.OtpKey)
        => EmailTemplates.RenderAsync(f.Store, key, values ?? Values(), f.Token, Policy);
    private static void NoWrites(WarehouseFixture f, string key = EmailTemplates.OtpKey)
    { f.NoWrites(); Assert.Empty(f.Store.AddedConfigurations); var call = Assert.Single(f.Store.Calls); Assert.Equal("FindCurrentConfigurationAsync", call.Method); Assert.Equal(key, call.Argument); }
    [Fact, Trait("CaseId", "EMAIL-TEMPLATE-RENDER-01"), Trait("Classification", "N")]
    public async Task OTP_render_encodes_user_HTML_and_appends_the_explicit_policy_footer()
    {
        using var f = new WarehouseFixture(); Template(f, body: "Hello {{recipientName}}, code {{otp}}"); var result = await Render(f, Values("<b>A & B</b>")); Assert.Equal("Hi <b>A & B</b>", result.Subject); Assert.Contains("&lt;b&gt;A &amp; B&lt;/b&gt;", result.HtmlContent); Assert.DoesNotContain("<b>", result.HtmlContent); Assert.Equal(Open + "Hello <b>A & B</b>, code 123456" + Footer + "</div>", WebUtility.HtmlDecode(result.HtmlContent)); NoWrites(f);
    }

    [Fact, Trait("CaseId", "EMAIL-TEMPLATE-RENDER-02"), Trait("Classification", "N")]
    public async Task Password_reset_link_is_clickable_encoded_and_has_no_OTP_footer()
    {
        using var f = new WarehouseFixture(); Template(f, "Reset {{recipientName}}", "Open {{resetLink}}", EmailTemplates.PasswordResetKey); var result = await Render(f, new Dictionary<string, string> { ["recipientName"] = "Alice", ["resetLink"] = "https://example.test/reset?a=1&b=2" }, EmailTemplates.PasswordResetKey); Assert.Equal("Reset Alice", result.Subject); Assert.Equal(Open + "Open <a href=\"https://example.test/reset?a=1&amp;b=2\">https://example.test/reset?a=1&amp;b=2</a></div>", result.HtmlContent); NoWrites(f, EmailTemplates.PasswordResetKey);
    }

    [Fact, Trait("CaseId", "EMAIL-TEMPLATE-RENDER-03"), Trait("Classification", "N")]
    public async Task Missing_security_template_uses_the_builtin_body_without_OTP_policy_reads()
    {
        using var f = new WarehouseFixture(); var result = await Render(f, new Dictionary<string, string> { ["recipientName"] = "Alice", ["occurredAt"] = "2027-01-11 10:00", ["failedAttempts"] = "2", ["maxFailedAttempts"] = "5", ["remainingAttempts"] = "3", ["lockoutMinutes"] = "15" }, EmailTemplates.FailedPasswordKey); Assert.Equal("Cảnh báo nhập sai mật khẩu FSCM", result.Subject); Assert.Equal(Open + "Xin chào Alice,<br />Có lần nhập sai mật khẩu cho tài khoản FSCM của bạn lúc 2027-01-11 10:00.<br />Đã nhập sai 2/5 lần; còn 3 lần trước khi khóa 15 phút.<br />Nếu không phải bạn thực hiện, vui lòng đặt lại mật khẩu hoặc liên hệ quản trị viên.</div>", WebUtility.HtmlDecode(result.HtmlContent)); NoWrites(f, EmailTemplates.FailedPasswordKey);
    }

    [Fact, Trait("CaseId", "EMAIL-TEMPLATE-RENDER-04"), Trait("Classification", "N")]
    public async Task Placeholder_like_user_data_is_replaced_only_once()
    {
        using var f = new WarehouseFixture(); Template(f, "OTP {{recipientName}}", "{{recipientName}} {{otp}}"); var result = await Render(f, Values("{{otp}}")); Assert.Equal("OTP {{otp}}", result.Subject); Assert.Equal(Open + "{{otp}} 123456" + Footer + "</div>", WebUtility.HtmlDecode(result.HtmlContent)); NoWrites(f);
    }

    [Fact, Trait("CaseId", "EMAIL-TEMPLATE-RENDER-05"), Trait("Classification", "A")]
    public async Task Template_store_failure_is_propagated()
    {
        using var f = new WarehouseFixture(); var error = new IOException("template unavailable"); f.Store.FailingMethod = "FindCurrentConfigurationAsync"; f.Store.Failure = error; Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => Render(f))); NoWrites(f);
    }

    [Fact, Trait("CaseId", "EMAIL-TEMPLATE-RENDER-06"), Trait("Classification", "A")]
    public async Task Missing_replacement_value_is_reported_without_sending_or_saving()
    {
        using var f = new WarehouseFixture(); Template(f); var error = await Assert.ThrowsAsync<KeyNotFoundException>(() => Render(f, new Dictionary<string, string> { ["recipientName"] = "Alice" })); Assert.Contains("otp", error.Message); NoWrites(f);
    }

    [Fact, Trait("CaseId", "EMAIL-TEMPLATE-RENDER-07"), Trait("Classification", "A")]
    public async Task Saved_array_is_rejected_instead_of_using_the_builtin_template()
    {
        using var f = new WarehouseFixture(); Template(f); f.Store.Configurations[0].ConfigValue = "[]";
        await f.Error(() => Render(f), "validation_error", "Mẫu email phải gồm subject và body dạng văn bản."); NoWrites(f);
    }

    [Fact, Trait("CaseId", "EMAIL-TEMPLATE-RENDER-08"), Trait("Classification", "B")]
    public async Task Control_characters_in_subject_replacement_are_replaced_with_spaces()
    {
        using var f = new WarehouseFixture(); Template(f); var result = await Render(f, Values("A\r\nB")); Assert.Equal("Hi A  B", result.Subject); Assert.Equal(Open + "Code 123456" + Footer + "</div>", WebUtility.HtmlDecode(result.HtmlContent)); NoWrites(f);
    }

    [Fact, Trait("CaseId", "EMAIL-TEMPLATE-RENDER-09"), Trait("Classification", "B")]
    public async Task CRLF_CR_and_LF_in_replacement_body_become_single_HTML_breaks()
    {
        using var f = new WarehouseFixture(); Template(f, body: "{{recipientName}} {{otp}}"); var result = await Render(f, Values("A\r\nB\rC\nD")); Assert.Equal("Hi A  B C D", result.Subject); Assert.Equal(Open + "A<br />B<br />C<br />D 123456" + Footer + "</div>", WebUtility.HtmlDecode(result.HtmlContent)); NoWrites(f);
    }

    [Fact, Trait("CaseId", "EMAIL-TEMPLATE-RENDER-10"), Trait("Classification", "B")]
    public async Task Empty_recipient_replacement_is_preserved_without_invented_validation()
    {
        using var f = new WarehouseFixture(); Template(f, body: "{{recipientName}} {{otp}}"); var result = await Render(f, Values("")); Assert.Equal("Hi ", result.Subject); Assert.Equal(Open + " 123456" + Footer + "</div>", WebUtility.HtmlDecode(result.HtmlContent)); NoWrites(f);
    }

}
