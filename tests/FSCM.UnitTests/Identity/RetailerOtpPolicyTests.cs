using System.Text.Json;
using FSCM.Application.Features.Identity;
using FSCM.Application.Features.WarehouseConfiguration;
namespace FSCM.UnitTests.Identity;

[Trait("ProductionMethod", "RetailerOtpPolicy.Parse(JsonElement value)")]
public sealed class RetailerOtpPolicyTests
{
    internal const string Json = "{\"codeLength\":6,\"lifetimeMinutes\":5,\"maxFailedAttempts\":5,\"resendCooldownSeconds\":60,\"accountRequestsPerHour\":5,\"ipRequestsPerHour\":20,\"setupTokenLifetimeMinutes\":10}";
    private static RetailerOtpPolicy Parse(string json)
    { using var document = JsonDocument.Parse(json); return RetailerOtpPolicy.Parse(document.RootElement); }
    private static void Invalid(string json)
    {
        var error = Assert.Throws<WarehouseConfigurationOperationException>(() => Parse(json)); Assert.Equal("validation_error", error.Code);
        Assert.Equal("Cấu hình OTP cần đủ số nguyên: độ dài 6–8, hạn 1–15 phút, số lần sai 1–10, gửi lại 30–300 giây, gửi/tài khoản/giờ 1–20, gửi/IP/giờ 1–100, hạn đặt mật khẩu 5–30 phút.", error.Message);
    }
    [Fact, Trait("CaseId", "OTP-POLICY-PARSE-01"), Trait("Classification", "N")]
    public void Current_values_are_deserialized_into_every_policy_field()
        => Assert.Equal(new RetailerOtpPolicy { CodeLength = 6, LifetimeMinutes = 5, MaxFailedAttempts = 5, ResendCooldownSeconds = 60, AccountRequestsPerHour = 5, IpRequestsPerHour = 20, SetupTokenLifetimeMinutes = 10 }, Parse(Json));
    [Fact, Trait("CaseId", "OTP-POLICY-PARSE-02"), Trait("Classification", "N")]
    public void Custom_values_inside_each_supported_range_are_preserved()
        => Assert.Equal(new RetailerOtpPolicy { CodeLength = 7, LifetimeMinutes = 10, MaxFailedAttempts = 4, ResendCooldownSeconds = 120, AccountRequestsPerHour = 10, IpRequestsPerHour = 50, SetupTokenLifetimeMinutes = 20 }, Parse("{\"codeLength\":7,\"lifetimeMinutes\":10,\"maxFailedAttempts\":4,\"resendCooldownSeconds\":120,\"accountRequestsPerHour\":10,\"ipRequestsPerHour\":50,\"setupTokenLifetimeMinutes\":20}"));
    [Fact, Trait("CaseId", "OTP-POLICY-PARSE-03"), Trait("Classification", "A")]
    public void Unknown_eighth_property_is_rejected() => Invalid(Json[..^1] + ",\"extra\":1}");
    [Fact, Trait("CaseId", "OTP-POLICY-PARSE-04"), Trait("Classification", "A")]
    public void String_numeric_value_is_rejected() => Invalid(Json.Replace("\"codeLength\":6", "\"codeLength\":\"6\""));
    [Fact, Trait("CaseId", "OTP-POLICY-PARSE-05"), Trait("Classification", "A")]
    public void Missing_required_property_is_rejected() => Invalid(Json.Replace(",\"setupTokenLifetimeMinutes\":10", ""));
    [Fact, Trait("CaseId", "OTP-POLICY-PARSE-06"), Trait("Classification", "B")]
    public void Code_length_one_below_six_is_rejected() => Invalid(Json.Replace("\"codeLength\":6", "\"codeLength\":5"));
    [Fact, Trait("CaseId", "OTP-POLICY-PARSE-07"), Trait("Classification", "B")]
    public void Maximum_eight_digit_code_length_is_preserved()
        => Assert.Equal(new RetailerOtpPolicy { CodeLength = 8, LifetimeMinutes = 5, MaxFailedAttempts = 5, ResendCooldownSeconds = 60, AccountRequestsPerHour = 5, IpRequestsPerHour = 20, SetupTokenLifetimeMinutes = 10 }, Parse(Json.Replace("\"codeLength\":6", "\"codeLength\":8")));
    [Fact, Trait("CaseId", "OTP-POLICY-PARSE-08"), Trait("Classification", "B")]
    public void Zero_lifetime_is_rejected() => Invalid(Json.Replace("\"lifetimeMinutes\":5", "\"lifetimeMinutes\":0"));
    [Fact, Trait("CaseId", "OTP-POLICY-PARSE-09"), Trait("Classification", "B")]
    public void Attempt_limit_one_over_ten_is_rejected() => Invalid(Json.Replace("\"maxFailedAttempts\":5", "\"maxFailedAttempts\":11"));
    [Fact, Trait("CaseId", "OTP-POLICY-PARSE-10"), Trait("Classification", "B")]
    public void Cooldown_one_second_below_thirty_is_rejected() => Invalid(Json.Replace("\"resendCooldownSeconds\":60", "\"resendCooldownSeconds\":29"));
}

// Four observable paths: preserve these without repeating Parse's parameter matrix to reach ten.
[Trait("ProductionMethod", "RetailerOtpPolicy.FromSnapshot(string json)")]
public sealed class RetailerOtpSnapshotTests
{
    [Fact, Trait("CaseId", "OTP-SNAPSHOT-01"), Trait("Classification", "N")]
    public void Full_snapshot_retains_its_frozen_policy_values()
        => Assert.Equal(new RetailerOtpPolicy { CodeLength = 8, LifetimeMinutes = 5, MaxFailedAttempts = 5, ResendCooldownSeconds = 60, AccountRequestsPerHour = 5, IpRequestsPerHour = 20, SetupTokenLifetimeMinutes = 10 }, RetailerOtpPolicy.FromSnapshot(RetailerOtpPolicyTests.Json.Replace("\"codeLength\":6", "\"codeLength\":8")));
    [Fact, Trait("CaseId", "OTP-SNAPSHOT-02"), Trait("Classification", "A")]
    public void Malformed_snapshot_JSON_is_not_replaced_with_defaults()
        => Assert.ThrowsAny<JsonException>(() => RetailerOtpPolicy.FromSnapshot("{"));
    [Fact, Trait("CaseId", "OTP-SNAPSHOT-03"), Trait("Classification", "B")]
    public void Exact_legacy_empty_object_returns_original_defaults()
        => Assert.Equal(new RetailerOtpPolicy { CodeLength = 6, LifetimeMinutes = 5, MaxFailedAttempts = 5, ResendCooldownSeconds = 60, AccountRequestsPerHour = 5, IpRequestsPerHour = 20, SetupTokenLifetimeMinutes = 10 }, RetailerOtpPolicy.FromSnapshot("{}"));
    [Fact, Trait("CaseId", "OTP-SNAPSHOT-04"), Trait("Classification", "A")]
    public void Whitespace_empty_object_is_validated_instead_of_using_the_exact_legacy_shortcut()
    { var error = Assert.Throws<WarehouseConfigurationOperationException>(() => RetailerOtpPolicy.FromSnapshot("{ }")); Assert.Equal("validation_error", error.Code); Assert.StartsWith("Cấu hình OTP cần đủ số nguyên:", error.Message); }
}
