using System.Text.Json;
using FSCM.Application.Features.Identity;
using FSCM.Domain.Authorization;

namespace FSCM.UnitTests.Identity;

// Direct identity targets replace the legacy Google/password-login workflow. Linking
// only uses a preprovisioned account; the store and token/password boundaries are fakes.

[Trait("ProductionMethod", "IdentityService.ExchangeGoogleAsync(GoogleIdentity identity, string? ipAddress, CancellationToken cancellationToken)")]
public sealed class IdentityExchangeGoogleTests
{
    [Fact, Trait("CaseId", "AUTH-GOOGLE-01"), Trait("Classification", "N")]
    public async Task An_email_provisioned_account_is_linked_once_with_exact_audit_metadata()
    {
        using var f = new AuthenticationFixture();
        var result = await f.Service.ExchangeGoogleAsync(new(" subject-001 ", " SALES@EXAMPLE.TEST "), "127.0.0.1", f.Token);
        f.Issued(result); Assert.Equal("subject-001", f.User.GoogleSubject); Assert.Equal(AuthenticationFixture.Now, f.User.UpdatedAt);
        Assert.Equal("subject-001", Assert.Single(f.Store.GoogleSubjects)); Assert.Equal("sales@example.test", Assert.Single(f.Store.Emails));
        var audit = Assert.Single(f.Store.Audits); Assert.NotEqual(Guid.Empty, audit.Id);
        Assert.Equal(AuthenticationFixture.UserId, audit.EntityId); Assert.Equal(AuthenticationFixture.UserId, audit.UserAccountId);
        Assert.Equal("UserAccount", audit.EntityName); Assert.Equal("GoogleIdentityLinked", audit.Action);
        Assert.Null(audit.OldValues); Assert.Equal(AuthenticationFixture.Now, audit.CreatedAt);
        using var json = JsonDocument.Parse(audit.NewValues!);
        Assert.Equal("subject-001", json.RootElement.GetProperty("GoogleSubject").GetString());
        Assert.Equal(1, f.Store.Saves);
        f.NoPasswordVerification(); f.AllTokensForwarded();
    }

    [Fact, Trait("CaseId", "AUTH-GOOGLE-02"), Trait("Classification", "N")]
    public async Task A_known_subject_uses_its_account_without_relinking_by_email()
    {
        using var f = new AuthenticationFixture();
        f.User.GoogleSubject = "subject-001"; f.Store.GoogleUser = f.User;
        var result = await f.Service.ExchangeGoogleAsync(new("subject-001", "sales@example.test"), "127.0.0.1", f.Token);
        f.Issued(result); Assert.Empty(f.Store.Emails); Assert.Empty(f.Store.Audits);
        Assert.Equal("subject-001", Assert.Single(f.Store.GoogleSubjects)); Assert.Equal(1, f.Store.Saves);
        f.NoPasswordVerification(); f.AllTokensForwarded();
    }

    [Fact, Trait("CaseId", "AUTH-GOOGLE-03"), Trait("Classification", "N")]
    public async Task Google_only_accounts_do_not_require_a_local_password_credential()
    {
        using var f = new AuthenticationFixture();
        f.User.GoogleSubject = "subject-001"; f.User.IdentityProvider = IdentityProviders.Google;
        f.Store.GoogleUser = f.User; f.Store.Credential = null;
        var result = await f.Service.ExchangeGoogleAsync(new("subject-001", "sales@example.test"), "127.0.0.1", f.Token);
        f.Issued(result, mustChange: false); Assert.Empty(f.Store.Emails); Assert.Empty(f.Store.Audits); Assert.Equal(1, f.Store.Saves);
        f.NoPasswordVerification(); f.AllTokensForwarded();
    }

    [Fact, Trait("CaseId", "AUTH-GOOGLE-04"), Trait("Classification", "A")]
    public async Task Google_login_does_not_create_an_unprovisioned_FSCM_account()
    {
        using var f = new AuthenticationFixture();
        f.Store.User = null;
        var error = await Assert.ThrowsAsync<IdentityOperationException>(() => f.Service.ExchangeGoogleAsync(new("subject-001", "sales@example.test"), null, f.Token));
        Assert.Equal("forbidden", error.Code); Assert.Equal("The Google identity has not been provisioned in FSCM.", error.Message);
        Assert.Single(f.Store.Emails); Assert.Empty(f.Store.CredentialQueries);
        f.NoIssuedTokens(); Assert.Empty(f.Store.Audits); Assert.Equal(0, f.Store.Saves);
        f.NoPasswordVerification(); f.AllTokensForwarded();
    }

    [Fact, Trait("CaseId", "AUTH-GOOGLE-05"), Trait("Classification", "A")]
    public async Task An_inactive_email_matched_account_is_not_linked()
    {
        using var f = new AuthenticationFixture();
        f.User.IsActive = false;
        var error = await Assert.ThrowsAsync<IdentityOperationException>(() => f.Service.ExchangeGoogleAsync(new("subject-001", "sales@example.test"), null, f.Token));
        Assert.Equal("forbidden", error.Code); Assert.Equal("The FSCM account is inactive.", error.Message);
        Assert.Null(f.User.GoogleSubject); Assert.Empty(f.Store.CredentialQueries);
        f.NoIssuedTokens(); Assert.Empty(f.Store.Audits); Assert.Equal(0, f.Store.Saves);
        f.NoPasswordVerification(); f.AllTokensForwarded();
    }

    [Fact, Trait("CaseId", "AUTH-GOOGLE-06"), Trait("Classification", "A")]
    public async Task An_email_already_linked_to_another_subject_cannot_be_relinked()
    {
        using var f = new AuthenticationFixture();
        f.User.GoogleSubject = "original-subject";
        var error = await Assert.ThrowsAsync<IdentityOperationException>(() => f.Service.ExchangeGoogleAsync(new("other-subject", "sales@example.test"), null, f.Token));
        Assert.Equal("conflict", error.Code); Assert.Equal("The FSCM account is already linked to another Google identity.", error.Message);
        Assert.Equal("original-subject", f.User.GoogleSubject); Assert.Empty(f.Store.CredentialQueries);
        f.NoIssuedTokens(); Assert.Empty(f.Store.Audits); Assert.Equal(0, f.Store.Saves);
        f.NoPasswordVerification(); f.AllTokensForwarded();
    }

    [Fact, Trait("CaseId", "AUTH-GOOGLE-07"), Trait("Classification", "A")]
    public async Task An_inactive_subject_matched_account_is_rejected_without_email_fallback()
    {
        using var f = new AuthenticationFixture();
        f.User.IsActive = false; f.User.GoogleSubject = "subject-001"; f.Store.GoogleUser = f.User;
        var error = await Assert.ThrowsAsync<IdentityOperationException>(() => f.Service.ExchangeGoogleAsync(new("subject-001", "sales@example.test"), null, f.Token));
        Assert.Equal("forbidden", error.Code); Assert.Equal("The FSCM account is inactive.", error.Message);
        Assert.Empty(f.Store.Emails); Assert.Empty(f.Store.CredentialQueries);
        f.NoIssuedTokens(); Assert.Empty(f.Store.Audits); Assert.Equal(0, f.Store.Saves);
        f.NoPasswordVerification(); f.AllTokensForwarded();
    }

    [Fact, Trait("CaseId", "AUTH-GOOGLE-08"), Trait("Classification", "B")]
    public async Task An_empty_trimmed_subject_is_invalid_before_any_store_query()
    {
        using var f = new AuthenticationFixture();
        var error = await Assert.ThrowsAsync<IdentityOperationException>(() => f.Service.ExchangeGoogleAsync(new(" ", "sales@example.test"), null, f.Token));
        Assert.Equal("invalid_token", error.Code); Assert.Equal("The token is invalid or has expired.", error.Message);
        Assert.Empty(f.Store.GoogleSubjects); Assert.Empty(f.Store.Emails);
        f.NoIssuedTokens(); Assert.Empty(f.Store.Audits); Assert.Equal(0, f.Store.Saves);
        f.NoPasswordVerification(); f.AllTokensForwarded();
    }

    [Fact, Trait("CaseId", "AUTH-GOOGLE-09"), Trait("Classification", "B")]
    public async Task A_subject_at_the_255_character_limit_is_linked_without_truncation()
    {
        using var f = new AuthenticationFixture();
        var subject = new string('s', 255);
        var result = await f.Service.ExchangeGoogleAsync(new(subject, "sales@example.test"), "127.0.0.1", f.Token);
        f.Issued(result); Assert.Equal(subject, f.User.GoogleSubject); Assert.Equal(subject, Assert.Single(f.Store.GoogleSubjects));
        var audit = Assert.Single(f.Store.Audits); using var json = JsonDocument.Parse(audit.NewValues!);
        Assert.Equal(subject, json.RootElement.GetProperty("GoogleSubject").GetString()); Assert.Equal(1, f.Store.Saves);
        f.NoPasswordVerification(); f.AllTokensForwarded();
    }

    [Fact, Trait("CaseId", "AUTH-GOOGLE-10"), Trait("Classification", "B")]
    public async Task A_subject_one_character_over_the_limit_is_invalid_before_lookup()
    {
        using var f = new AuthenticationFixture();
        var error = await Assert.ThrowsAsync<IdentityOperationException>(() => f.Service.ExchangeGoogleAsync(new(new string('s', 256), "sales@example.test"), null, f.Token));
        Assert.Equal("invalid_token", error.Code); Assert.Equal("The token is invalid or has expired.", error.Message);
        Assert.Empty(f.Store.GoogleSubjects); Assert.Empty(f.Store.Emails);
        f.NoIssuedTokens(); Assert.Empty(f.Store.Audits); Assert.Equal(0, f.Store.Saves);
        f.NoPasswordVerification(); f.AllTokensForwarded();
    }

}

[Trait("ProductionMethod", "IdentityService.LookupLoginAsync(string identifier, CancellationToken cancellationToken)")]
public sealed class IdentityLookupLoginTests
{
    [Fact, Trait("CaseId", "AUTH-LOOKUP-01"), Trait("Classification", "N")]
    public async Task Staff_accounts_do_not_request_retailer_activation()
    {
        using var f = new AuthenticationFixture();
        var result = await f.Service.LookupLoginAsync(" SALES@EXAMPLE.TEST ", f.Token);
        Assert.False(result.RequiresActivation); Assert.Equal("sales@example.test", Assert.Single(f.Store.Emails));
        Assert.Empty(f.Store.CredentialQueries); Assert.Empty(f.Store.Phones);
        f.NoIssuedTokens(); Assert.Empty(f.Store.Audits); Assert.Equal(0, f.Store.Saves);
        f.NoPasswordVerification(); f.AllTokensForwarded();
    }

    [Fact, Trait("CaseId", "AUTH-LOOKUP-02"), Trait("Classification", "N")]
    public async Task An_active_retailer_does_not_need_an_activation_lookup()
    {
        using var f = new AuthenticationFixture();
        f.AsRetailer();
        var result = await f.Service.LookupLoginAsync("sales@example.test", f.Token);
        Assert.False(result.RequiresActivation); Assert.Empty(f.Store.CredentialQueries);
        Assert.Equal("sales@example.test", Assert.Single(f.Store.Emails));
        f.NoIssuedTokens(); Assert.Empty(f.Store.Audits); Assert.Equal(0, f.Store.Saves);
        f.NoPasswordVerification(); f.AllTokensForwarded();
    }

    [Fact, Trait("CaseId", "AUTH-LOOKUP-03"), Trait("Classification", "N")]
    public async Task An_inactive_retailer_with_a_credential_does_not_repeat_OTP_activation()
    {
        using var f = new AuthenticationFixture();
        f.AsRetailer(active: false);
        var result = await f.Service.LookupLoginAsync("sales@example.test", f.Token);
        Assert.False(result.RequiresActivation); Assert.Equal(AuthenticationFixture.UserId, Assert.Single(f.Store.CredentialQueries));
        f.NoIssuedTokens(); Assert.Empty(f.Store.Audits); Assert.Equal(0, f.Store.Saves);
        f.NoPasswordVerification(); f.AllTokensForwarded();
    }

    [Fact, Trait("CaseId", "AUTH-LOOKUP-04"), Trait("Classification", "N")]
    public async Task An_inactive_retailer_without_a_credential_requires_activation()
    {
        using var f = new AuthenticationFixture();
        f.AsRetailer(active: false); f.Store.Credential = null;
        var result = await f.Service.LookupLoginAsync("sales@example.test", f.Token);
        Assert.True(result.RequiresActivation); Assert.Equal(AuthenticationFixture.UserId, Assert.Single(f.Store.CredentialQueries));
        f.NoIssuedTokens(); Assert.Empty(f.Store.Audits); Assert.Equal(0, f.Store.Saves);
        f.NoPasswordVerification(); f.AllTokensForwarded();
    }

    [Fact, Trait("CaseId", "AUTH-LOOKUP-05"), Trait("Classification", "A")]
    public async Task An_unknown_identifier_is_not_found()
    {
        using var f = new AuthenticationFixture();
        f.Store.User = null;
        var error = await Assert.ThrowsAsync<IdentityOperationException>(() => f.Service.LookupLoginAsync("sales@example.test", f.Token));
        Assert.Equal("not_found", error.Code); Assert.Equal("Không tìm thấy tài khoản với Email hoặc số điện thoại này.", error.Message);
        Assert.Empty(f.Store.CredentialQueries);
        f.NoIssuedTokens(); Assert.Empty(f.Store.Audits); Assert.Equal(0, f.Store.Saves);
        f.NoPasswordVerification(); f.AllTokensForwarded();
    }

    [Fact, Trait("CaseId", "AUTH-LOOKUP-06"), Trait("Classification", "A")]
    public async Task A_malformed_email_is_rejected_before_lookup()
    {
        using var f = new AuthenticationFixture();
        var error = await Assert.ThrowsAsync<IdentityOperationException>(() => f.Service.LookupLoginAsync("x@", f.Token));
        Assert.Equal("validation_error", error.Code); Assert.Equal("A valid email address is required.", error.Message);
        Assert.Empty(f.Store.Emails); Assert.Empty(f.Store.Phones);
        f.NoIssuedTokens(); Assert.Empty(f.Store.Audits); Assert.Equal(0, f.Store.Saves);
        f.NoPasswordVerification(); f.AllTokensForwarded();
    }

    [Fact, Trait("CaseId", "AUTH-LOOKUP-07"), Trait("Classification", "A")]
    public async Task A_phone_number_not_starting_with_zero_is_rejected()
    {
        using var f = new AuthenticationFixture();
        var error = await Assert.ThrowsAsync<IdentityOperationException>(() => f.Service.LookupLoginAsync("1901234567", f.Token));
        Assert.Equal("validation_error", error.Code); Assert.Equal("Phone number must contain 10 digits and start with 0.", error.Message);
        Assert.Empty(f.Store.Emails); Assert.Empty(f.Store.Phones);
        f.NoIssuedTokens(); Assert.Empty(f.Store.Audits); Assert.Equal(0, f.Store.Saves);
        f.NoPasswordVerification(); f.AllTokensForwarded();
    }

    [Fact, Trait("CaseId", "AUTH-LOOKUP-08"), Trait("Classification", "B")]
    public async Task An_empty_identifier_is_rejected_before_lookup()
    {
        using var f = new AuthenticationFixture();
        var error = await Assert.ThrowsAsync<IdentityOperationException>(() => f.Service.LookupLoginAsync("", f.Token));
        Assert.Equal("validation_error", error.Code); Assert.Equal("Phone number must contain 10 digits and start with 0.", error.Message);
        Assert.Empty(f.Store.Emails); Assert.Empty(f.Store.Phones);
        f.NoIssuedTokens(); Assert.Empty(f.Store.Audits); Assert.Equal(0, f.Store.Saves);
        f.NoPasswordVerification(); f.AllTokensForwarded();
    }

    [Fact, Trait("CaseId", "AUTH-LOOKUP-09"), Trait("Classification", "B")]
    public async Task A_phone_identifier_with_exactly_ten_digits_is_accepted()
    {
        using var f = new AuthenticationFixture();
        var result = await f.Service.LookupLoginAsync(" 0901234567 ", f.Token);
        Assert.False(result.RequiresActivation); Assert.Equal("0901234567", Assert.Single(f.Store.Phones));
        Assert.Empty(f.Store.Emails); Assert.Empty(f.Store.CredentialQueries);
        f.NoIssuedTokens(); Assert.Empty(f.Store.Audits); Assert.Equal(0, f.Store.Saves);
        f.NoPasswordVerification(); f.AllTokensForwarded();
    }

    [Fact, Trait("CaseId", "AUTH-LOOKUP-10"), Trait("Classification", "B")]
    public async Task An_eleven_digit_phone_identifier_is_rejected()
    {
        using var f = new AuthenticationFixture();
        var error = await Assert.ThrowsAsync<IdentityOperationException>(() => f.Service.LookupLoginAsync("09012345678", f.Token));
        Assert.Equal("validation_error", error.Code); Assert.Equal("Phone number must contain 10 digits and start with 0.", error.Message);
        Assert.Empty(f.Store.Emails); Assert.Empty(f.Store.Phones);
        f.NoIssuedTokens(); Assert.Empty(f.Store.Audits); Assert.Equal(0, f.Store.Saves);
        f.NoPasswordVerification(); f.AllTokensForwarded();
    }

}
