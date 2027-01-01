using FSCM.Application.Features.Identity;
using Microsoft.Extensions.Logging;
namespace FSCM.UnitTests.Identity;

// URL guard complements the request tests using real identity/settings services over controlled stores.
[Trait("ProductionMethod", "PasswordResetService.RequestAsync(string email, CancellationToken cancellationToken)")]
public sealed class PasswordResetRequestGuardTests
{
    [Fact, Trait("CaseId", "RESET-REQUEST-01"), Trait("Classification", "B")]
    public async Task Unconfigured_reset_URL_returns_no_token_and_warns_without_sending_email()
    {
        using var token = new CancellationTokenSource(); var sender = new Sender(); var logger = new Logger();
        // The guard must short-circuit before either required sealed collaborator is dereferenced.
        var service = new PasswordResetService(null!, sender, null!, new PasswordResetOptions { ResetUrl = "" }, logger);
        Assert.Null(await service.RequestAsync("user@example.test", token.Token)); Assert.Equal(0, sender.Calls);
        Assert.Equal((LogLevel.Warning, (Exception?)null, "PasswordReset:ResetUrl is not configured; password reset email was not sent."), Assert.Single(logger.Rows));
    }
    private sealed class Sender : ITransactionalEmailSender
    {
        internal int Calls;
        public Task SendRetailerActivationOtpAsync(string email, string name, string otp, CancellationToken ct)
        { Calls++; throw new InvalidOperationException("URL guard must not send OTP."); }
        public Task SendRetailerAccountCreatedAsync(RetailerAccountCreatedEmail email, CancellationToken ct)
        { Calls++; throw new InvalidOperationException("URL guard must not send account email."); }
        public Task SendPasswordResetAsync(string email, string name, string link, int minutes, CancellationToken ct)
        { Calls++; throw new InvalidOperationException("URL guard must not send reset email."); }
    }
    private sealed class Logger : ILogger<PasswordResetService>
    {
        internal List<(LogLevel Level, Exception? Error, string Message)> Rows { get; } = [];
        public bool IsEnabled(LogLevel level) => true;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public void Log<TState>(LogLevel level, EventId eventId, TState state, Exception? error, Func<TState, Exception?, string> formatter)
            => Rows.Add((level, error, formatter(state, error)));
    }
}
