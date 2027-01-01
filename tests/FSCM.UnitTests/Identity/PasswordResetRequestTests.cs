using FSCM.Application.Features.Identity;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;
using FSCM.UnitTests.WarehouseConfiguration;
using Microsoft.Extensions.Logging;
namespace FSCM.UnitTests.Identity;
[Trait("ProductionMethod", "PasswordResetService.RequestAsync(string email, CancellationToken cancellationToken)")]
public sealed class PasswordResetRequestTests
{
    private sealed class Fixture : IDisposable
    {
        internal readonly RecoveryFixture Identity = new();
        internal ConfigurationReadStore Configuration = new();
        internal readonly Sender Mail = new(); internal readonly Logger Log = new();
        internal string Url = "https://web.test/reset";
        internal Task<string?> Request(string email = " RESET@example.test ") =>
            new PasswordResetService(Identity.Service, Mail, new PasswordResetSettings(Configuration),
                new PasswordResetOptions { ResetUrl = Url }, Log).RequestAsync(email, Identity.Token);
        internal void Issued()
        {
            var row = Assert.Single(Identity.Store.AddedAccounts); Assert.Equal(RecoveryFixture.UserId, row.UserAccountId);
            Assert.Equal(AccountTokenPurposes.PasswordReset, row.Purpose); Assert.Equal("digest:new-refresh", row.TokenHash);
            Assert.Equal(RecoveryFixture.Now, row.CreatedAt); Assert.Equal(RecoveryFixture.Now.AddMinutes(30), row.ExpiresAt);
            Assert.Equal(1, Identity.Store.Saves); Assert.Null(row.ConsumedAt);
            Assert.Equal(("auth.password_reset", Identity.Token), Assert.Single(Configuration.Calls)); Identity.AllTokens();
        }
        internal void Sent(string link)
        { Assert.Equal(("reset@example.test", "Sales User", link, 30, Identity.Token), Assert.Single(Mail.Calls)); }
        public void Dispose() => Identity.Dispose();
    }
    private sealed class Sender : ITransactionalEmailSender
    {
        internal List<(string Email, string Name, string Link, int Minutes, CancellationToken Token)> Calls = [];
        internal Action? BeforeSend; internal Exception? Failure;
        public Task SendPasswordResetAsync(string email, string name, string link, int minutes, CancellationToken ct)
        { Calls.Add((email, name, link, minutes, ct)); BeforeSend?.Invoke(); if (Failure is not null) throw Failure; return Task.CompletedTask; }
        public Task SendRetailerActivationOtpAsync(string email, string name, string otp, CancellationToken ct) => throw new InvalidOperationException("Unexpected OTP email.");
        public Task SendRetailerAccountCreatedAsync(RetailerAccountCreatedEmail email, CancellationToken ct) => throw new InvalidOperationException("Unexpected account email.");
    }
    private sealed class Logger : ILogger<PasswordResetService>
    {
        internal List<(LogLevel Level, Exception? Error, string Message)> Rows = [];
        public bool IsEnabled(LogLevel level) => true;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? exception, Func<TState, Exception?, string> formatter) => Rows.Add((level, exception, formatter(state, exception)));
    }
    [Fact, Trait("CaseId", "RESET-REQUEST-02"), Trait("Classification", "N")]
    public async Task Configured_URL_receives_a_query_token_and_email_uses_the_saved_policy_lifetime()
    {
        using var f = new Fixture(); Assert.Equal("new-refresh", await f.Request()); f.Issued();
        f.Sent("https://web.test/reset?token=new-refresh"); Assert.Empty(f.Log.Rows);
    }
    [Fact, Trait("CaseId", "RESET-REQUEST-03"), Trait("Classification", "N")]
    public async Task URL_with_an_existing_query_appends_token_with_an_ampersand()
    {
        using var f = new Fixture(); f.Url = "https://web.test/reset?lang=vi";
        Assert.Equal("new-refresh", await f.Request()); f.Issued(); f.Sent("https://web.test/reset?lang=vi&token=new-refresh");
    }
    [Fact, Trait("CaseId", "RESET-REQUEST-04"), Trait("Classification", "N")]
    public async Task Unknown_email_returns_null_without_creating_a_token_or_sending_email()
    {
        using var f = new Fixture(); Assert.Null(await f.Request("unknown@example.test"));
        Assert.Empty(f.Mail.Calls); Assert.Empty(f.Log.Rows); f.Identity.NoWrites();
        Assert.Equal("FindUserByEmailAsync", Assert.Single(f.Identity.Store.Calls).Method);
    }
    [Fact, Trait("CaseId", "RESET-REQUEST-05"), Trait("Classification", "A")]
    public async Task Delivery_failure_is_logged_but_current_implementation_still_returns_the_issued_raw_token()
    {
        using var f = new Fixture(); var error = new IOException("mail unavailable"); f.Mail.Failure = error;
        Assert.Equal("new-refresh", await f.Request()); f.Issued(); f.Sent("https://web.test/reset?token=new-refresh");
        Assert.Equal((LogLevel.Warning, (Exception?)error, "Password reset email could not be delivered."), Assert.Single(f.Log.Rows));
    }
    [Fact, Trait("CaseId", "RESET-REQUEST-06"), Trait("Classification", "A")]
    public async Task Cancellation_during_delivery_propagates_after_the_token_has_been_saved()
    {
        using var f = new Fixture(); var error = new OperationCanceledException(f.Identity.Token);
        f.Mail.BeforeSend = f.Identity.Cancel; f.Mail.Failure = error;
        Assert.Same(error, await Assert.ThrowsAnyAsync<OperationCanceledException>(() => f.Request()));
        f.Issued(); Assert.Single(f.Mail.Calls); Assert.Empty(f.Log.Rows);
    }
    [Fact, Trait("CaseId", "RESET-REQUEST-07"), Trait("Classification", "A")]
    public async Task Policy_store_failure_prevents_identity_lookup_and_email_delivery()
    {
        using var f = new Fixture(); var error = new IOException("policy unavailable"); f.Configuration = new() { Failure = error };
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.Request()));
        Assert.Empty(f.Identity.Store.Calls); Assert.Empty(f.Mail.Calls); Assert.Empty(f.Log.Rows); f.Identity.NoWrites();
    }
    [Fact, Trait("CaseId", "RESET-REQUEST-08"), Trait("Classification", "A")]
    public async Task Token_save_failure_prevents_email_delivery_and_is_not_hidden_by_the_mail_catch()
    {
        using var f = new Fixture(); var error = new IOException("identity unavailable");
        f.Identity.Store.FailingMethod = "SaveChangesAsync"; f.Identity.Store.Failure = error;
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.Request()));
        Assert.Single(f.Identity.Store.AddedAccounts); Assert.Equal(1, f.Identity.Store.Saves); Assert.Empty(f.Mail.Calls); Assert.Empty(f.Log.Rows);
    }
    [Fact, Trait("CaseId", "RESET-REQUEST-09"), Trait("Classification", "B")]
    public async Task Request_one_second_inside_the_resend_cooldown_returns_null_without_email()
    {
        using var f = new Fixture(); f.Identity.Account.CreatedAt = RecoveryFixture.Now.AddSeconds(-59);
        Assert.Null(await f.Request()); Assert.Empty(f.Mail.Calls); f.Identity.NoWrites(); Assert.Single(f.Configuration.Calls);
    }
    [Fact, Trait("CaseId", "RESET-REQUEST-10"), Trait("Classification", "B")]
    public async Task Request_at_the_exact_resend_cooldown_boundary_issues_and_sends_a_new_token()
    {
        using var f = new Fixture(); f.Identity.Account.CreatedAt = RecoveryFixture.Now.AddSeconds(-60);
        Assert.Equal("new-refresh", await f.Request()); f.Issued(); f.Sent("https://web.test/reset?token=new-refresh");
    }
}
