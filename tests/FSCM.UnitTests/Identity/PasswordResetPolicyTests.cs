using System.Text.Json;
using FSCM.Application.Features.Identity;
using FSCM.Application.Features.WarehouseConfiguration;
namespace FSCM.UnitTests.Identity;

[Trait("ProductionMethod", "PasswordResetPolicy.Parse(JsonElement value)")]
public sealed class PasswordResetPolicyTests
{
    private static PasswordResetPolicy Parse(string json)
    { using var document = JsonDocument.Parse(json); return PasswordResetPolicy.Parse(document.RootElement); }
    private static void Invalid(string json)
    { var error = Assert.Throws<WarehouseConfigurationOperationException>(() => Parse(json)); Assert.Equal("validation_error", error.Code); Assert.Equal("Cấu hình đặt lại mật khẩu cần đủ số nguyên: chờ gửi lại 30–3600 giây, hiệu lực liên kết 5–1440 phút.", error.Message); }
    [Theory, InlineData("RESET-POLICY-01", 60, 30), InlineData("RESET-POLICY-02", 120, 60), Trait("Classification", "N")]
    public void Normal_integer_policy_values_are_preserved(string caseId, int cooldown, int lifetime)
        => Assert.Equal(new PasswordResetPolicy { ResendCooldownSeconds = cooldown, LinkLifetimeMinutes = lifetime }, Parse(JsonSerializer.Serialize(new { resendCooldownSeconds = cooldown, linkLifetimeMinutes = lifetime })));
    [Fact, Trait("CaseId", "RESET-POLICY-03"), Trait("Classification", "A")]
    public void Unknown_third_property_is_rejected() => Invalid("{\"resendCooldownSeconds\":60,\"linkLifetimeMinutes\":30,\"extra\":1}");
    [Fact, Trait("CaseId", "RESET-POLICY-04"), Trait("Classification", "A")]
    public void Fractional_cooldown_is_rejected() => Invalid("{\"resendCooldownSeconds\":60.5,\"linkLifetimeMinutes\":30}");
    [Theory, InlineData("RESET-POLICY-05", 30), InlineData("RESET-POLICY-06", 3600), Trait("Classification", "B")]
    public void Inclusive_cooldown_endpoints_are_preserved(string caseId, int cooldown)
        => Assert.Equal(new PasswordResetPolicy { ResendCooldownSeconds = cooldown, LinkLifetimeMinutes = 30 }, Parse(JsonSerializer.Serialize(new { resendCooldownSeconds = cooldown, linkLifetimeMinutes = 30 })));
    [Theory, InlineData("RESET-POLICY-07", 29, 30), InlineData("RESET-POLICY-08", 3601, 30), InlineData("RESET-POLICY-09", 60, 4), InlineData("RESET-POLICY-10", 60, 1441), Trait("Classification", "B")]
    public void Values_immediately_outside_supported_ranges_are_rejected(string caseId, int cooldown, int lifetime)
        => Invalid(JsonSerializer.Serialize(new { resendCooldownSeconds = cooldown, linkLifetimeMinutes = lifetime }));
}
