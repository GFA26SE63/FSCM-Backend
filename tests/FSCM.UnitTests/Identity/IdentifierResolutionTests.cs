using FSCM.API.Contracts.Identity;

namespace FSCM.UnitTests.Identity;

[Trait("ProductionMethod", "LoginRequest.get_ResolvedIdentifier()")]
public sealed class LoginRequestIdentifierTests
{
    [Theory, Trait("Classification", "N")]
    [InlineData("LOGIN-ID-01", "primary@example.test", "0901234567", "legacy@example.test", "primary@example.test")]
    [InlineData("LOGIN-ID-02", "  primary@example.test  ", "0901234567", null, "  primary@example.test  ")]
    public void Identifier_wins_over_both_legacy_fields(string caseId, string? identifier, string? phone, string? email, string expected)
    {
        Assert.StartsWith("LOGIN-ID-", caseId);
        var request = new LoginRequest(identifier, null, email, phone);
        Assert.Equal(expected, request.ResolvedIdentifier);
        Assert.Equal(identifier, request.Identifier);
        Assert.Equal(phone, request.Phone);
        Assert.Equal(email, request.Email);
        Assert.Null(request.Password);
    }

    [Theory, Trait("Classification", "N")]
    [InlineData("LOGIN-ID-03", null, "0901234567", "legacy@example.test", "0901234567")]
    public void Legacy_phone_is_used_before_email(string caseId, string? identifier, string? phone, string? email, string expected)
    {
        Assert.StartsWith("LOGIN-ID-", caseId);
        var request = new LoginRequest(identifier, null, email, phone);
        Assert.Equal(expected, request.ResolvedIdentifier);
        Assert.Equal(identifier, request.Identifier);
        Assert.Equal(phone, request.Phone);
        Assert.Equal(email, request.Email);
        Assert.Null(request.Password);
    }

    [Theory, Trait("Classification", "N")]
    [InlineData("LOGIN-ID-04", null, null, "legacy@example.test", "legacy@example.test")]
    public void Legacy_email_is_used_when_identifier_and_phone_are_absent(string caseId, string? identifier, string? phone, string? email, string expected)
    {
        Assert.StartsWith("LOGIN-ID-", caseId);
        var request = new LoginRequest(identifier, null, email, phone);
        Assert.Equal(expected, request.ResolvedIdentifier);
        Assert.Equal(identifier, request.Identifier);
        Assert.Equal(phone, request.Phone);
        Assert.Equal(email, request.Email);
        Assert.Null(request.Password);
    }

    [Theory, Trait("Classification", "A")]
    [InlineData("LOGIN-ID-05", "not a valid account", "0901234567", null, "not a valid account")]
    public void Malformed_identifier_is_forwarded_for_service_validation(string caseId, string? identifier, string? phone, string? email, string expected)
    {
        Assert.StartsWith("LOGIN-ID-", caseId);
        var request = new LoginRequest(identifier, null, email, phone);
        Assert.Equal(expected, request.ResolvedIdentifier);
        Assert.Equal(identifier, request.Identifier);
        Assert.Equal(phone, request.Phone);
        Assert.Equal(email, request.Email);
        Assert.Null(request.Password);
    }

    [Theory, Trait("Classification", "A")]
    [InlineData("LOGIN-ID-06", " \t", "0901234567", "legacy@example.test", "0901234567")]
    [InlineData("LOGIN-ID-07", " \t", "  ", "legacy@example.test", "legacy@example.test")]
    public void Whitespace_primary_fields_fall_back_to_the_next_usable_field(string caseId, string? identifier, string? phone, string? email, string expected)
    {
        Assert.StartsWith("LOGIN-ID-", caseId);
        var request = new LoginRequest(identifier, null, email, phone);
        Assert.Equal(expected, request.ResolvedIdentifier);
        Assert.Equal(identifier, request.Identifier);
        Assert.Equal(phone, request.Phone);
        Assert.Equal(email, request.Email);
        Assert.Null(request.Password);
    }

    [Theory, Trait("Classification", "B")]
    [InlineData("LOGIN-ID-08", null, null, null, "")]
    [InlineData("LOGIN-ID-09", "", "", "legacy@example.test", "legacy@example.test")]
    [InlineData("LOGIN-ID-10", null, null, "", "")]
    public void Absent_and_zero_length_fields_keep_the_current_fallback(string caseId, string? identifier, string? phone, string? email, string expected)
    {
        Assert.StartsWith("LOGIN-ID-", caseId);
        var request = new LoginRequest(identifier, null, email, phone);
        Assert.Equal(expected, request.ResolvedIdentifier);
        Assert.Equal(identifier, request.Identifier);
        Assert.Equal(phone, request.Phone);
        Assert.Equal(email, request.Email);
        Assert.Null(request.Password);
    }

}

[Trait("ProductionMethod", "RequestRetailerOtpRequest.get_ResolvedIdentifier()")]
public sealed class RequestRetailerOtpRequestIdentifierTests
{
    [Theory, Trait("Classification", "N")]
    [InlineData("OTP-REQUEST-ID-01", "retailer@example.test", null, "retailer@example.test")]
    [InlineData("OTP-REQUEST-ID-02", null, "0901234567", "0901234567")]
    [InlineData("OTP-REQUEST-ID-03", "retailer@example.test", "0901234567", "retailer@example.test")]
    [InlineData("OTP-REQUEST-ID-04", "  retailer@example.test  ", "0901234567", "  retailer@example.test  ")]
    public void Identifier_and_legacy_phone_follow_null_precedence(string caseId, string? identifier, string? phone, string expected)
    {
        Assert.StartsWith("OTP-REQUEST-ID-", caseId);
        var request = new RequestRetailerOtpRequest(phone, Identifier: identifier);
        Assert.Equal(expected, request.ResolvedIdentifier);
        Assert.Equal(identifier, request.Identifier);
        Assert.Equal(phone, request.Phone);
        Assert.Null(request.Channel);
    }

    [Theory, Trait("Classification", "A")]
    [InlineData("OTP-REQUEST-ID-05", " \t", "0901234567", " \t")]
    [InlineData("OTP-REQUEST-ID-06", "malformed identifier", "0901234567", "malformed identifier")]
    [InlineData("OTP-REQUEST-ID-07", null, "not-a-phone", "not-a-phone")]
    public void The_resolver_forwards_invalid_nonnull_values_for_service_validation(string caseId, string? identifier, string? phone, string expected)
    {
        Assert.StartsWith("OTP-REQUEST-ID-", caseId);
        var request = new RequestRetailerOtpRequest(phone, Identifier: identifier);
        Assert.Equal(expected, request.ResolvedIdentifier);
        Assert.Equal(identifier, request.Identifier);
        Assert.Equal(phone, request.Phone);
        Assert.Null(request.Channel);
    }

    [Theory, Trait("Classification", "B")]
    [InlineData("OTP-REQUEST-ID-08", null, null, "")]
    [InlineData("OTP-REQUEST-ID-09", "", "0901234567", "")]
    [InlineData("OTP-REQUEST-ID-10", null, "", "")]
    public void Null_and_empty_values_are_distinct_in_null_coalescing(string caseId, string? identifier, string? phone, string expected)
    {
        Assert.StartsWith("OTP-REQUEST-ID-", caseId);
        var request = new RequestRetailerOtpRequest(phone, Identifier: identifier);
        Assert.Equal(expected, request.ResolvedIdentifier);
        Assert.Equal(identifier, request.Identifier);
        Assert.Equal(phone, request.Phone);
        Assert.Null(request.Channel);
    }

}

[Trait("ProductionMethod", "VerifyRetailerOtpRequest.get_ResolvedIdentifier()")]
public sealed class VerifyRetailerOtpRequestIdentifierTests
{
    [Theory, Trait("Classification", "N")]
    [InlineData("OTP-VERIFY-ID-01", "retailer@example.test", null, "retailer@example.test")]
    [InlineData("OTP-VERIFY-ID-02", null, "0901234567", "0901234567")]
    [InlineData("OTP-VERIFY-ID-03", "retailer@example.test", "0901234567", "retailer@example.test")]
    [InlineData("OTP-VERIFY-ID-04", "  retailer@example.test  ", "0901234567", "  retailer@example.test  ")]
    public void Identifier_and_legacy_phone_follow_null_precedence(string caseId, string? identifier, string? phone, string expected)
    {
        Assert.StartsWith("OTP-VERIFY-ID-", caseId);
        var request = new VerifyRetailerOtpRequest(phone, "123456", identifier);
        Assert.Equal(expected, request.ResolvedIdentifier);
        Assert.Equal(identifier, request.Identifier);
        Assert.Equal(phone, request.Phone);
        Assert.Equal("123456", request.Code);
    }

    [Theory, Trait("Classification", "A")]
    [InlineData("OTP-VERIFY-ID-05", " \t", "0901234567", " \t")]
    [InlineData("OTP-VERIFY-ID-06", "malformed identifier", "0901234567", "malformed identifier")]
    [InlineData("OTP-VERIFY-ID-07", null, "not-a-phone", "not-a-phone")]
    public void The_resolver_forwards_invalid_nonnull_values_for_service_validation(string caseId, string? identifier, string? phone, string expected)
    {
        Assert.StartsWith("OTP-VERIFY-ID-", caseId);
        var request = new VerifyRetailerOtpRequest(phone, "123456", identifier);
        Assert.Equal(expected, request.ResolvedIdentifier);
        Assert.Equal(identifier, request.Identifier);
        Assert.Equal(phone, request.Phone);
        Assert.Equal("123456", request.Code);
    }

    [Theory, Trait("Classification", "B")]
    [InlineData("OTP-VERIFY-ID-08", null, null, "")]
    [InlineData("OTP-VERIFY-ID-09", "", "0901234567", "")]
    [InlineData("OTP-VERIFY-ID-10", null, "", "")]
    public void Null_and_empty_values_are_distinct_in_null_coalescing(string caseId, string? identifier, string? phone, string expected)
    {
        Assert.StartsWith("OTP-VERIFY-ID-", caseId);
        var request = new VerifyRetailerOtpRequest(phone, "123456", identifier);
        Assert.Equal(expected, request.ResolvedIdentifier);
        Assert.Equal(identifier, request.Identifier);
        Assert.Equal(phone, request.Phone);
        Assert.Equal("123456", request.Code);
    }

}
