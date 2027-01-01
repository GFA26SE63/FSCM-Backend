using FSCM.Application.Features.WarehouseConfiguration;
using System.Text.Json;
namespace FSCM.UnitTests.WarehouseConfiguration;

[Trait("ProductionMethod", "EmailTemplates.ParseAndValidate(string key, JsonElement value)")]
public sealed class EmailTemplateValidationTests
{
    private const string RangeError = "Tiêu đề email từ 1–200 ký tự, không xuống dòng; nội dung từ 1–10000 ký tự.";
    private static EmailTemplate Parse(string subject = "Custom", string body = "Code {{otp}}", string key = EmailTemplates.OtpKey)
        => EmailTemplates.ParseAndValidate(key, JsonSerializer.SerializeToElement(new { subject, body }));
    private static void Error(Action action, string message)
    { var error = Assert.Throws<WarehouseConfigurationOperationException>(action); Assert.Equal("validation_error", error.Code); Assert.Equal(message, error.Message); }
    [Fact, Trait("CaseId", "EMAIL-TEMPLATE-VALIDATE-01"), Trait("Classification", "N")]
    public void Valid_OTP_template_preserves_whitespace_and_plain_text()
    {
        Assert.Equal(new EmailTemplate(" Custom ", " <b>Code {{otp}}</b> "), Parse(" Custom ", " <b>Code {{otp}}</b> "));
    }

    [Fact, Trait("CaseId", "EMAIL-TEMPLATE-VALIDATE-02"), Trait("Classification", "N")]
    public void Password_reset_template_accepts_the_reset_link_placeholder()
    {
        Assert.Equal(new EmailTemplate("Reset", "Open {{resetLink}} for {{recipientName}}"), Parse("Reset", "Open {{resetLink}} for {{recipientName}}", EmailTemplates.PasswordResetKey));
    }

    [Fact, Trait("CaseId", "EMAIL-TEMPLATE-VALIDATE-03"), Trait("Classification", "A")]
    public void Unknown_template_key_is_rejected()
    {
        Error(() => Parse(key: "email.unknown"), "Mẫu email phải gồm subject và body dạng văn bản.");
    }

    [Fact, Trait("CaseId", "EMAIL-TEMPLATE-VALIDATE-04"), Trait("Classification", "A")]
    public void Extra_JSON_properties_are_rejected()
    {
        Error(() => EmailTemplates.ParseAndValidate(EmailTemplates.OtpKey, JsonSerializer.SerializeToElement(new { subject = "Custom", body = "Code {{otp}}", extra = true })), "Mẫu email phải gồm subject và body dạng văn bản.");
    }

    [Fact, Trait("CaseId", "EMAIL-TEMPLATE-VALIDATE-05"), Trait("Classification", "A")]
    public void Missing_required_OTP_placeholder_is_rejected()
    {
        Error(() => Parse(body: "Code unavailable"), "Nội dung email phải giữ biến {{otp}}.");
    }

    [Fact, Trait("CaseId", "EMAIL-TEMPLATE-VALIDATE-06"), Trait("Classification", "A")]
    public void Unsupported_placeholder_is_rejected()
    {
        Error(() => Parse(body: "{{otp}} {{unknown}}"), "Mẫu email chứa biến không được hỗ trợ hoặc sai cú pháp {{tenBien}}.");
    }

    [Fact, Trait("CaseId", "EMAIL-TEMPLATE-VALIDATE-07"), Trait("Classification", "B")]
    public void Two_hundred_character_subject_is_accepted()
    {
        var subject = new string('s', 200); var result = Parse(subject); Assert.Equal(subject, result.Subject); Assert.Equal("Code {{otp}}", result.Body);
    }

    [Fact, Trait("CaseId", "EMAIL-TEMPLATE-VALIDATE-08"), Trait("Classification", "B")]
    public void Two_hundred_one_character_subject_is_rejected()
    {
        Error(() => Parse(new string('s', 201)), RangeError);
    }

    [Fact, Trait("CaseId", "EMAIL-TEMPLATE-VALIDATE-09"), Trait("Classification", "B")]
    public void Ten_thousand_character_body_is_accepted()
    {
        var body = new string('b', 9993) + "{{otp}}"; var result = Parse(body: body); Assert.Equal("Custom", result.Subject); Assert.Equal(10000, result.Body.Length); Assert.Equal(body, result.Body);
    }

    [Fact, Trait("CaseId", "EMAIL-TEMPLATE-VALIDATE-10"), Trait("Classification", "B")]
    public void Ten_thousand_one_character_body_is_rejected()
    {
        Error(() => Parse(body: new string('b', 9994) + "{{otp}}"), RangeError);
    }

}
