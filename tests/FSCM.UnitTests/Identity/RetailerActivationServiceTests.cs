using FSCM.Application.Features.Identity;
using FSCM.Domain.Entities;
using static FSCM.UnitTests.Identity.ActivationFixture;

namespace FSCM.UnitTests.Identity;

[Trait("ProductionMethod", "RetailerActivationService.RequestOtpAsync(string phone, string? channel, string? ipAddress, CancellationToken cancellationToken)")]
public sealed class RetailerActivationRequestTests
{
    [Fact, Trait("CaseId", "ACTIVATION-REQUEST-01"), Trait("Classification", "N")]
    public async Task Default_email_request_normalizes_identifier_and_saves_before_delivery()
    {
        using var f = new ActivationFixture(); var result = await f.Request("  AN@EXAMPLE.TEST  "); f.Requested(result);
        Assert.Equal("an@example.test", Assert.Single(f.Store.Calls.Where(c => c.Method == "FindUserByEmailAsync")).Argument);
        Assert.DoesNotContain(f.Store.Calls, c => c.Method == "FindUserByPhoneAsync"); Assert.Empty(f.Delivery.SmsCalls);
    }

    [Fact, Trait("CaseId", "ACTIVATION-REQUEST-02"), Trait("Classification", "N")]
    public async Task SMS_default_uses_normalized_phone_and_does_not_require_an_email()
    {
        using var f = new ActivationFixture(); f.Options.DefaultOtpChannel = "Sms"; f.Store.User!.Email = null;
        var result = await f.Request("(090) 123-4567"); f.Requested(result, "Sms");
        Assert.Equal("0901234567", Assert.Single(f.Store.Calls.Where(c => c.Method == "FindUserByPhoneAsync")).Argument); Assert.Empty(f.Delivery.EmailCalls);
    }

    [Fact, Trait("CaseId", "ACTIVATION-REQUEST-03"), Trait("Classification", "N")]
    public async Task Failed_SMS_falls_back_to_email_with_the_same_challenge_and_code()
    {
        using var f = new ActivationFixture(); f.Delivery.SmsFailure = new IOException("SMS unavailable");
        var result = await f.Request(channel: "Sms"); f.Requested(result);
        Assert.Equal(Assert.Single(f.Delivery.SmsCalls).Code, Assert.Single(f.Delivery.EmailCalls).Code);
        Assert.Equal(new[] { "AddChallenge", "Save", "Sms", "Email" }, f.Trace);
    }

    [Fact, Trait("CaseId", "ACTIVATION-REQUEST-04"), Trait("Classification", "A")]
    public async Task Non_retailer_account_cannot_request_an_activation_code()
    {
        using var f = new ActivationFixture(); f.Store.User!.Role = "Operator";
        await f.Error(() => f.Request(), "forbidden", "Chỉ tài khoản Retailer được kích hoạt qua OTP."); f.NoRequests();
        Assert.DoesNotContain(f.Store.Calls, c => c.Method == "FindRetailerByUserIdAsync");
    }

    [Fact, Trait("CaseId", "ACTIVATION-REQUEST-05"), Trait("Classification", "A")]
    public async Task Unsupported_channel_is_rejected_before_account_lookup()
    {
        using var f = new ActivationFixture();
        await f.Error(() => f.Request(channel: "Zalo"), "validation_error", "Kênh OTP không hợp lệ. Chỉ hỗ trợ Sms hoặc Email."); f.NoRequests(); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "ACTIVATION-REQUEST-06"), Trait("Classification", "A")]
    public async Task SMS_failure_without_fallback_consumes_the_undelivered_challenge()
    {
        using var f = new ActivationFixture(); f.Options.FallbackToEmail = false; f.Delivery.SmsFailure = new IOException("SMS down");
        await f.Error(() => f.Request(channel: "Sms"), "sms_delivery_failed", "Không thể gửi SMS OTP. Vui lòng thử lại sau hoặc chọn nhận OTP qua email.");
        var challenge = Assert.Single(f.Store.AddedChallenges); Assert.Equal(Now, challenge.ConsumedAt); Assert.Null(challenge.VerifiedAt);
        Assert.Equal(UserId, challenge.UserAccountId); Assert.Equal(Now.AddMinutes(5), challenge.ExpiresAt);
        Assert.Equal(new[] { f.Token, CancellationToken.None }, f.Store.SaveTokens);
        Assert.Equal(new[] { "AddChallenge", "Save", "Sms", "Save" }, f.Trace); Assert.Single(f.Delivery.SmsCalls); Assert.Empty(f.Delivery.EmailCalls);
        Assert.All(f.Store.Calls.Where(c => c.Method != "SaveChangesAsync"), c => Assert.Equal(f.Token, c.Token));
        Assert.False(f.Store.User!.IsActive); Assert.Empty(f.Store.AddedCredentials); f.AssertUnusedLogin();
    }

    [Fact, Trait("CaseId", "ACTIVATION-REQUEST-07"), Trait("Classification", "B")]
    public async Task A_new_request_is_allowed_at_the_exact_sixty_second_cooldown_boundary()
    {
        using var f = new ActivationFixture(); var old = f.Seed(); old.CreatedAt = Now.AddSeconds(-60);
        var result = await f.Request(); f.Requested(result); Assert.Null(old.ConsumedAt);
        Assert.Equal((UserId, Now.AddHours(-1)), Assert.IsType<(Guid, DateTimeOffset)>(f.Store.Calls.Single(c => c.Method == "CountRequestsForAccountAsync").Argument));
    }

    [Fact, Trait("CaseId", "ACTIVATION-REQUEST-08"), Trait("Classification", "B")]
    public async Task One_tick_before_cooldown_end_the_request_is_rate_limited()
    {
        using var f = new ActivationFixture(); var old = f.Seed(); old.CreatedAt = Now.AddSeconds(-60).AddTicks(1);
        await f.Error(() => f.Request(), "rate_limited", "Vui lòng chờ 60 giây trước khi gửi lại OTP."); f.NoRequests();
        Assert.DoesNotContain(f.Store.Calls, c => c.Method == "CountRequestsForAccountAsync");
    }

    [Fact, Trait("CaseId", "ACTIVATION-REQUEST-09"), Trait("Classification", "B")]
    public async Task The_fifth_existing_request_reaches_the_hourly_account_limit()
    {
        using var f = new ActivationFixture(); f.Store.AccountCount = 5;
        await f.Error(() => f.Request(), "rate_limited", "Đã vượt giới hạn gửi OTP theo tài khoản. Vui lòng thử lại sau."); f.NoRequests();
        Assert.Equal((UserId, Now.AddHours(-1)), Assert.IsType<(Guid, DateTimeOffset)>(f.Store.Calls.Single(c => c.Method == "CountRequestsForAccountAsync").Argument));
        Assert.DoesNotContain(f.Store.Calls, c => c.Method == "CountRequestsForIpAsync");
    }

    [Fact, Trait("CaseId", "ACTIVATION-REQUEST-10"), Trait("Classification", "B")]
    public async Task The_twentieth_existing_IP_request_reaches_the_hourly_network_limit()
    {
        using var f = new ActivationFixture(); f.Store.IpCount = 20;
        await f.Error(() => f.Request(), "rate_limited", "Đã vượt giới hạn gửi OTP từ địa chỉ mạng này."); f.NoRequests();
        Assert.Equal(("127.0.0.1", Now.AddHours(-1)), Assert.IsType<(string, DateTimeOffset)>(f.Store.Calls.Single(c => c.Method == "CountRequestsForIpAsync").Argument));
    }

}

[Trait("ProductionMethod", "RetailerActivationService.VerifyOtpAsync(string phone, string code, CancellationToken cancellationToken)")]
public sealed class RetailerActivationVerifyTests
{
    [Fact, Trait("CaseId", "ACTIVATION-VERIFY-01"), Trait("Classification", "N")]
    public async Task Correct_code_marks_verification_and_persists_only_the_setup_token_digest()
    {
        using var f = new ActivationFixture(); var challenge = f.Seed(); var result = await f.Verify(); f.Verified(result, challenge);
        Assert.Equal("0901234567", Assert.Single(f.Store.Calls.Where(c => c.Method == "FindUserByPhoneAsync")).Argument);
    }

    [Fact, Trait("CaseId", "ACTIVATION-VERIFY-02"), Trait("Classification", "N")]
    public async Task Verification_uses_the_challenges_frozen_eight_digit_and_setup_lifetime_policy()
    {
        using var f = new ActivationFixture(); var challenge = f.Seed(); f.Tokens.ExpectedCode = "12345678";
        challenge.PolicySnapshot = PolicyJson.Replace("\"codeLength\":6", "\"codeLength\":8").Replace("\"setupTokenLifetimeMinutes\":10", "\"setupTokenLifetimeMinutes\":30");
        var result = await f.Verify("12345678", "  AN@EXAMPLE.TEST  "); f.Verified(result, challenge, 30, "12345678");
        Assert.Equal("an@example.test", Assert.Single(f.Store.Calls.Where(c => c.Method == "FindUserByEmailAsync")).Argument);
    }

    [Fact, Trait("CaseId", "ACTIVATION-VERIFY-03"), Trait("Classification", "A")]
    public async Task Missing_challenge_rejects_verification_without_token_generation()
    {
        using var f = new ActivationFixture(); await f.Error(() => f.Verify(), "invalid_otp", "OTP không đúng."); f.NoRequests(); Assert.Empty(f.Tokens.HashCalls);
    }

    [Fact, Trait("CaseId", "ACTIVATION-VERIFY-04"), Trait("Classification", "A")]
    public async Task Consumed_challenge_cannot_be_verified_again()
    {
        using var f = new ActivationFixture(); var challenge = f.Seed(); challenge.ConsumedAt = Now.AddSeconds(-1);
        await f.Error(() => f.Verify(), "otp_expired", "OTP đã hết hạn. Vui lòng yêu cầu mã mới."); f.NoRequests(); Assert.Empty(f.Tokens.HashCalls);
    }

    [Fact, Trait("CaseId", "ACTIVATION-VERIFY-05"), Trait("Classification", "A")]
    public async Task Already_verified_challenge_cannot_issue_another_setup_token()
    {
        using var f = new ActivationFixture(); f.Seed(setup: true);
        await f.Error(() => f.Verify(), "otp_expired", "OTP đã hết hạn. Vui lòng yêu cầu mã mới."); f.NoRequests(); Assert.Empty(f.Tokens.HashCalls);
    }

    [Fact, Trait("CaseId", "ACTIVATION-VERIFY-06"), Trait("Classification", "A")]
    public async Task Wrong_code_increments_the_attempt_counter_and_reports_remaining_attempts()
    {
        using var f = new ActivationFixture(); var challenge = f.Seed();
        await f.Error(() => f.Verify("000000"), "invalid_otp", "OTP không đúng. Còn 4 lần thử.");
        Assert.Equal(1, challenge.FailedAttemptCount); Assert.Null(challenge.ConsumedAt); Assert.Null(challenge.VerifiedAt); Assert.Null(challenge.SetupTokenHash);
        Assert.Equal(f.Token, Assert.Single(f.Store.SaveTokens)); Assert.Equal($"{UserId:N}:000000", Assert.Single(f.Tokens.HashCalls));
        Assert.Equal(0, f.Tokens.Generated); Assert.Empty(f.Store.AddedCredentials); f.AssertUnusedLogin(); f.AllTokens();
    }

    [Fact, Trait("CaseId", "ACTIVATION-VERIFY-07"), Trait("Classification", "B")]
    public async Task Challenge_is_expired_at_its_exact_expiry_instant()
    {
        using var f = new ActivationFixture(); var challenge = f.Seed(); challenge.ExpiresAt = Now;
        await f.Error(() => f.Verify(), "otp_expired", "OTP đã hết hạn. Vui lòng yêu cầu mã mới."); f.NoRequests(); Assert.Empty(f.Tokens.HashCalls);
    }

    [Fact, Trait("CaseId", "ACTIVATION-VERIFY-08"), Trait("Classification", "B")]
    public async Task One_tick_before_expiry_the_correct_code_can_still_be_verified()
    {
        using var f = new ActivationFixture(); var challenge = f.Seed(); challenge.ExpiresAt = Now.AddTicks(1);
        var result = await f.Verify(); f.Verified(result, challenge);
    }

    [Fact, Trait("CaseId", "ACTIVATION-VERIFY-11"), Trait("Classification", "B")]
    public async Task Third_wrong_attempt_uses_the_stored_limit_but_keeps_the_current_fixed_five_attempt_message()
    {
        using var f = new ActivationFixture(); var challenge = f.Seed(); challenge.FailedAttemptCount = 2;
        challenge.PolicySnapshot = PolicyJson.Replace("\"maxFailedAttempts\":5", "\"maxFailedAttempts\":3");
        await f.Error(() => f.Verify("000000"), "otp_attempts_exceeded", "OTP đã bị khóa sau 5 lần nhập sai. Vui lòng yêu cầu mã mới.");
        Assert.Equal(3, challenge.FailedAttemptCount); Assert.Equal(Now, challenge.ConsumedAt);
        Assert.Null(challenge.VerifiedAt); Assert.Null(challenge.SetupTokenHash); Assert.Equal(0, f.Tokens.Generated);
        Assert.Equal(f.Token, Assert.Single(f.Store.SaveTokens)); f.AssertUnusedLogin(); f.AllTokens();
    }

    [Fact, Trait("CaseId", "ACTIVATION-VERIFY-10"), Trait("Classification", "B")]
    public async Task The_fifth_wrong_attempt_consumes_the_challenge_and_stops_setup_issuance()
    {
        using var f = new ActivationFixture(); var challenge = f.Seed(); challenge.FailedAttemptCount = 4;
        await f.Error(() => f.Verify("000000"), "otp_attempts_exceeded", "OTP đã bị khóa sau 5 lần nhập sai. Vui lòng yêu cầu mã mới.");
        Assert.Equal(5, challenge.FailedAttemptCount); Assert.Equal(Now, challenge.ConsumedAt); Assert.Null(challenge.VerifiedAt); Assert.Null(challenge.SetupTokenHash);
        Assert.Equal(f.Token, Assert.Single(f.Store.SaveTokens)); Assert.Equal(0, f.Tokens.Generated); f.AssertUnusedLogin(); f.AllTokens();
    }

}

[Trait("ProductionMethod", "RetailerActivationService.SetPasswordAsync(string setupToken, string password, string? ipAddress, CancellationToken cancellationToken)")]
public sealed class RetailerActivationSetPasswordTests
{
    [Fact, Trait("CaseId", "ACTIVATION-SETPASSWORD-01"), Trait("Classification", "A")]
    public async Task Unknown_setup_token_is_rejected_before_account_lookup()
    {
        using var f = new ActivationFixture(); await f.Error(() => f.SetPassword(), "invalid_token", "The token is invalid or has expired."); f.NoRequests();
        Assert.Equal(ActivationTokens.SetupHash, Assert.Single(f.Store.Calls).Argument);
    }

    [Fact, Trait("CaseId", "ACTIVATION-SETPASSWORD-02"), Trait("Classification", "A")]
    public async Task Consumed_setup_challenge_cannot_set_a_password()
    {
        using var f = new ActivationFixture(); var challenge = f.Seed(setup: true); challenge.ConsumedAt = Now.AddSeconds(-1);
        await f.Error(() => f.SetPassword(), "invalid_token", "The token is invalid or has expired."); f.NoRequests(); Assert.False(f.Store.User!.IsActive);
    }

    [Fact, Trait("CaseId", "ACTIVATION-SETPASSWORD-03"), Trait("Classification", "A")]
    public async Task Setup_challenge_without_verification_is_rejected()
    {
        using var f = new ActivationFixture(); var challenge = f.Seed(setup: true); challenge.VerifiedAt = null;
        await f.Error(() => f.SetPassword(), "invalid_token", "The token is invalid or has expired."); f.NoRequests(); Assert.False(f.Store.User!.IsActive);
    }

    [Fact, Trait("CaseId", "ACTIVATION-SETPASSWORD-04"), Trait("Classification", "A")]
    public async Task Account_disappearing_after_challenge_lookup_is_rejected()
    {
        using var f = new ActivationFixture(); var challenge = f.Seed(setup: true); f.Store.User = null;
        await f.Error(() => f.SetPassword(), "invalid_token", "The token is invalid or has expired."); f.NoRequests(); Assert.Null(challenge.ConsumedAt);
    }

    [Fact, Trait("CaseId", "ACTIVATION-SETPASSWORD-05"), Trait("Classification", "A")]
    public async Task Already_active_account_cannot_be_activated_with_another_setup_token()
    {
        using var f = new ActivationFixture(); var challenge = f.Seed(setup: true); f.Store.User!.IsActive = true;
        await f.Error(() => f.SetPassword(), "conflict", "Tài khoản đã được kích hoạt."); f.NoRequests(); Assert.Null(challenge.ConsumedAt);
    }

    [Fact, Trait("CaseId", "ACTIVATION-SETPASSWORD-08"), Trait("Classification", "A")]
    public async Task Save_failure_after_existing_credential_update_propagates_before_login()
    {
        using var f = new ActivationFixture(); var challenge = f.Seed(setup: true); var failure = new IOException("save failed"); f.Store.SaveFailure = failure;
        var credential = new UserCredential { Id = Guid.NewGuid(), UserAccountId = UserId, PasswordHash = "old-hash", FailedLoginCount = 3,
            LockoutEndAt = Now.AddMinutes(15), MustChangePassword = true, CreatedAt = Now.AddDays(-5), UpdatedAt = Now.AddDays(-5) }; f.Store.Credential = credential;
        Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => f.SetPassword()));
        Assert.Equal("stored-password-digest", credential.PasswordHash); Assert.Equal(0, credential.FailedLoginCount); Assert.Null(credential.LockoutEndAt); Assert.False(credential.MustChangePassword);
        Assert.Equal(Now, credential.PasswordChangedAt); Assert.Equal(Now, credential.UpdatedAt); Assert.Equal(Now.AddDays(-5), credential.CreatedAt);
        Assert.True(f.Store.User!.IsActive); Assert.Equal(Now, f.Store.User.UpdatedAt); Assert.Equal(Now, challenge.ConsumedAt);
        Assert.Empty(f.Store.AddedCredentials); Assert.Equal(f.Token, Assert.Single(f.Store.SaveTokens)); f.AssertUnusedLogin(); f.AllTokens();
    }

    [Fact, Trait("CaseId", "ACTIVATION-SETPASSWORD-09"), Trait("Classification", "B")]
    public async Task Setup_token_is_expired_at_the_exact_setup_deadline()
    {
        using var f = new ActivationFixture(); var challenge = f.Seed(setup: true); challenge.SetupTokenExpiresAt = Now;
        await f.Error(() => f.SetPassword(), "invalid_token", "The token is invalid or has expired."); f.NoRequests(); Assert.False(f.Store.User!.IsActive);
    }

    [Fact, Trait("CaseId", "ACTIVATION-SETPASSWORD-10"), Trait("Classification", "B")]
    public async Task Eleven_character_password_is_rejected_after_trimming_without_hashing()
    {
        using var f = new ActivationFixture(); var challenge = f.Seed(setup: true);
        await f.Error(() => f.SetPassword("  Abcdefg1!xy  "), "validation_error", "Password must be at least 12 characters and contain uppercase, lowercase, numeric, and special characters.");
        f.NoRequests(); Assert.Null(challenge.ConsumedAt); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "FindCredentialAsync");
    }

}
