using FSCM.Application.Features.Identity;
namespace FSCM.UnitTests.Identity;

// Eight representation/error cases; no length or channel-list business rule exists to pad to ten.
[Trait("ProductionMethod", "OtpChannels.Normalize(string? value)")]
public sealed class OtpChannelNormalizationTests
{
    [Theory, InlineData("OTP-CHANNEL-01", "Sms", "Sms"), InlineData("OTP-CHANNEL-02", "Email", "Email"), InlineData("OTP-CHANNEL-03", " sMs ", "Sms"), InlineData("OTP-CHANNEL-04", " eMaIl ", "Email"), Trait("Classification", "N")]
    public void Supported_channels_are_trimmed_and_canonicalized(string caseId, string value, string expected)
        => Assert.Equal(expected, OtpChannels.Normalize(value));
    [Fact, Trait("CaseId", "OTP-CHANNEL-05"), Trait("Classification", "A")]
    public void Unsupported_delivery_channel_is_rejected_with_the_current_error()
    { var error = Assert.Throws<IdentityOperationException>(() => OtpChannels.Normalize("Push")); Assert.Equal("validation_error", error.Code); Assert.Equal("Kênh OTP không hợp lệ. Chỉ hỗ trợ Sms hoặc Email.", error.Message); }
    [Theory, InlineData("OTP-CHANNEL-06", null), InlineData("OTP-CHANNEL-07", ""), InlineData("OTP-CHANNEL-08", " \r\n "), Trait("Classification", "B")]
    public void Absent_or_blank_selection_leaves_channel_choice_to_the_caller(string caseId, string? value)
        => Assert.Null(OtpChannels.Normalize(value));
}
