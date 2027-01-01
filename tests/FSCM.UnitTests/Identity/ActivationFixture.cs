using FSCM.Application.Features.Identity;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.Identity;

internal sealed class ActivationFixture : IDisposable
{
    internal static readonly DateTimeOffset Now = new(2027, 1, 11, 3, 0, 0, TimeSpan.Zero);
    internal static readonly Guid UserId = Guid.Parse("d1000000-0000-0000-0000-000000000001");
    internal const string PolicyJson = "{\"codeLength\":6,\"lifetimeMinutes\":5,\"maxFailedAttempts\":5,\"resendCooldownSeconds\":60,\"accountRequestsPerHour\":5,\"ipRequestsPerHour\":20,\"setupTokenLifetimeMinutes\":10}";
    internal const string Password = "Password1!abc";
    private readonly CancellationTokenSource cancellation = new();
    internal CancellationToken Token => cancellation.Token;
    internal List<string> Trace { get; } = [];
    internal ActivationReadStore Store { get; }
    internal ActivationDelivery Delivery { get; }
    internal ActivationTokens Tokens { get; } = new();
    internal ActivationPasswords Passwords { get; } = new();
    internal AuthenticationStore UnusedIdentityStore { get; } = new();
    internal RetailerActivationOptions Options { get; } = new();
    internal ActivationFixture()
    {
        Store = new(Trace); Delivery = new(Trace);
        Store.User = new UserAccount { Id = UserId, Phone = "0901234567", Email = "an@example.test",
            FullName = "An", Role = SystemRoles.Retailer, IdentityProvider = "Local", IsActive = false };
        Store.Retailer = new Retailer { Id = Guid.Parse("d2000000-0000-0000-0000-000000000001"),
            UserAccountId = UserId, Code = "RT-001", Name = "Cửa hàng An", Status = "Active" };
    }
    internal RetailerActivationService Service => new(Store, Delivery, Delivery, Options, Tokens, Passwords,
        new IdentityService(UnusedIdentityStore, Passwords, Tokens, new Clock()), new Clock());
    internal RetailerActivationService WithIdentity(IdentityService identity) => new(Store, Delivery, Delivery, Options, Tokens, Passwords, identity, new Clock());
    internal Task<OtpRequestResult> Request(string identifier = "0901234567", string? channel = null)
    { Tokens.AcceptAnyOtp = true; return Service.RequestOtpAsync(identifier, channel, "  127.0.0.1  ", Token); }
    internal Task<OtpVerificationResult> Verify(string code = "123456", string identifier = "0901234567") =>
        Service.VerifyOtpAsync(identifier, code, Token);
    internal Task<AuthenticationResult> SetPassword(string password = Password) => Service.SetPasswordAsync("setup-value", password, "127.0.0.1", Token);
    internal RetailerActivationChallenge Seed(bool setup = false)
    {
        var challenge = new RetailerActivationChallenge { Id = Guid.Parse("d3000000-0000-0000-0000-000000000001"),
            UserAccountId = UserId, OtpHash = ActivationTokens.OtpHash, CreatedAt = Now.AddMinutes(-1),
            ExpiresAt = Now.AddMinutes(4), PolicySnapshot = PolicyJson };
        if (setup) { challenge.VerifiedAt = Now.AddSeconds(-1); challenge.SetupTokenHash = ActivationTokens.SetupHash; challenge.SetupTokenExpiresAt = Now.AddMinutes(10); Store.Setup = challenge; }
        Store.Latest = challenge; return challenge;
    }
    internal async Task Error(Func<Task> act, string code, string message)
    { var error = await Assert.ThrowsAsync<IdentityOperationException>(act); Assert.Equal(code, error.Code); Assert.Equal(message, error.Message); }
    internal void NoRequests()
    {
        Assert.Empty(Store.AddedChallenges); Assert.Empty(Store.AddedCredentials); Assert.Empty(Store.SaveTokens);
        Assert.Empty(Delivery.EmailCalls); Assert.Empty(Delivery.SmsCalls); Assert.Equal(0, Tokens.Generated);
        Assert.Empty(Passwords.HashCalls); AssertUnusedLogin(); AllTokens();
    }
    internal void AssertUnusedLogin()
    { Assert.Empty(UnusedIdentityStore.Phones); Assert.Empty(UnusedIdentityStore.Emails); Assert.Empty(UnusedIdentityStore.Added); }
    internal void AllTokens() => Assert.All(Store.Calls, c => Assert.Equal(Token, c.Token));
    internal void Requested(OtpRequestResult result, string channel = "Email")
    {
        var challenge = Assert.Single(Store.AddedChallenges); Assert.NotEqual(Guid.Empty, challenge.Id);
        Assert.Equal(UserId, challenge.UserAccountId); Assert.Equal(Now, challenge.CreatedAt); Assert.Equal(Now.AddMinutes(5), challenge.ExpiresAt);
        Assert.Equal("127.0.0.1", challenge.RequestedIpAddress); Assert.Equal(0, challenge.FailedAttemptCount);
        Assert.Null(challenge.ConsumedAt); Assert.Null(challenge.VerifiedAt); Assert.Null(challenge.SetupTokenHash); Assert.Null(challenge.SetupTokenExpiresAt);
        Assert.Equal(ActivationTokens.OtpHash, challenge.OtpHash);
        using var policy = System.Text.Json.JsonDocument.Parse(challenge.PolicySnapshot);
        Assert.Equal(7, policy.RootElement.EnumerateObject().Count()); Assert.Equal(6, policy.RootElement.GetProperty("codeLength").GetInt32());
        Assert.Equal(5, policy.RootElement.GetProperty("lifetimeMinutes").GetInt32()); Assert.Equal(5, policy.RootElement.GetProperty("maxFailedAttempts").GetInt32());
        Assert.Equal(60, policy.RootElement.GetProperty("resendCooldownSeconds").GetInt32()); Assert.Equal(5, policy.RootElement.GetProperty("accountRequestsPerHour").GetInt32());
        Assert.Equal(20, policy.RootElement.GetProperty("ipRequestsPerHour").GetInt32()); Assert.Equal(10, policy.RootElement.GetProperty("setupTokenLifetimeMinutes").GetInt32());
        Assert.Equal(channel, result.Channel); Assert.Equal(channel == "Email" ? "a**@example.test" : "090****567", result.MaskedDestination);
        Assert.Equal(channel == "Email" ? "a**@example.test" : null, result.MaskedEmail);
        Assert.Equal(Now.AddMinutes(5), result.ExpiresAt); Assert.Equal(Now.AddSeconds(60), result.ResendAvailableAt);
        Assert.Equal(6, result.CodeLength); Assert.Equal(5, result.MaxFailedAttempts); Assert.Equal(5, result.LifetimeMinutes);
        var code = channel == "Email" ? Assert.Single(Delivery.EmailCalls).Code : Assert.Single(Delivery.SmsCalls).Code;
        Assert.Matches("^[0-9]{6}$", code); Assert.Equal($"{UserId:N}:{code}", Assert.Single(Tokens.HashCalls));
        Assert.Equal(Token, Assert.Single(Store.SaveTokens)); Assert.True(Trace.IndexOf("Save") < Trace.IndexOf(channel));
        Assert.All(Delivery.EmailCalls, c => { Assert.Equal("an@example.test", c.Address); Assert.Equal("An", c.Name); Assert.Equal(Token, c.Token); Assert.Equal(new RetailerOtpPolicy(), c.Policy); });
        Assert.All(Delivery.SmsCalls, c => { Assert.Equal("0901234567", c.Phone); Assert.Equal(Token, c.Token); Assert.Equal(new RetailerOtpPolicy(), c.Policy); });
        Assert.Empty(Store.AddedCredentials); Assert.False(Store.User!.IsActive); Assert.Equal(0, Tokens.Generated); AssertUnusedLogin(); AllTokens();
    }
    internal void Verified(OtpVerificationResult result, RetailerActivationChallenge challenge, int setupMinutes = 10, string code = "123456")
    {
        Assert.Equal("setup-value", result.SetupToken); Assert.Equal(Now.AddMinutes(setupMinutes), result.ExpiresAt);
        Assert.Equal(Now, challenge.VerifiedAt); Assert.Equal(ActivationTokens.SetupHash, challenge.SetupTokenHash);
        Assert.Equal(Now.AddMinutes(setupMinutes), challenge.SetupTokenExpiresAt); Assert.Null(challenge.ConsumedAt);
        Assert.Equal(0, challenge.FailedAttemptCount); Assert.Equal(1, Tokens.Generated);
        Assert.Equal(new[] { $"{UserId:N}:{code}", "setup-value" }, Tokens.HashCalls);
        Assert.Equal(Token, Assert.Single(Store.SaveTokens)); Assert.Empty(Store.AddedChallenges); Assert.Empty(Store.AddedCredentials);
        Assert.Empty(Delivery.EmailCalls); Assert.Empty(Delivery.SmsCalls); Assert.False(Store.User!.IsActive); AssertUnusedLogin(); AllTokens();
    }
    public void Dispose() => cancellation.Dispose();
    private sealed class Clock : TimeProvider { public override DateTimeOffset GetUtcNow() => Now; }
}

internal sealed class ActivationReadStore(List<string> trace) : IRetailerActivationStore
{
    internal UserAccount? User { get; set; }
    internal Retailer? Retailer { get; set; }
    internal UserCredential? Credential { get; set; }
    internal RetailerActivationChallenge? Latest { get; set; }
    internal RetailerActivationChallenge? Setup { get; set; }
    internal int AccountCount { get; set; }
    internal int IpCount { get; set; }
    internal Exception? CredentialFailure { get; set; }
    internal Exception? SaveFailure { get; set; }
    internal List<(string Method, object? Argument, CancellationToken Token)> Calls { get; } = [];
    internal List<CancellationToken> SaveTokens { get; } = [];
    internal List<RetailerActivationChallenge> AddedChallenges { get; } = [];
    internal List<UserCredential> AddedCredentials { get; } = [];
    public Task<UserAccount?> FindUserByEmailAsync(string email, CancellationToken ct)
    { Calls.Add((nameof(FindUserByEmailAsync), email, ct)); return Task.FromResult(User?.Email?.ToLowerInvariant() == email ? User : null); }
    public Task<UserAccount?> FindUserByPhoneAsync(string phone, CancellationToken ct)
    { Calls.Add((nameof(FindUserByPhoneAsync), phone, ct)); return Task.FromResult(User?.Phone == phone ? User : null); }
    public Task<UserAccount?> FindUserByIdAsync(Guid id, CancellationToken ct)
    { Calls.Add((nameof(FindUserByIdAsync), id, ct)); return Task.FromResult(User?.Id == id ? User : null); }
    public Task<UserCredential?> FindCredentialAsync(Guid id, CancellationToken ct)
    { Calls.Add((nameof(FindCredentialAsync), id, ct)); if (CredentialFailure is not null) throw CredentialFailure; return Task.FromResult(Credential); }
    public Task<Retailer?> FindRetailerByUserIdAsync(Guid id, CancellationToken ct)
    { Calls.Add((nameof(FindRetailerByUserIdAsync), id, ct)); return Task.FromResult(Retailer?.UserAccountId == id ? Retailer : null); }
    public Task<RetailerActivationChallenge?> FindLatestAsync(Guid id, CancellationToken ct)
    { Calls.Add((nameof(FindLatestAsync), id, ct)); return Task.FromResult(Latest?.UserAccountId == id ? Latest : null); }
    public Task<RetailerActivationChallenge?> FindBySetupTokenHashAsync(string hash, CancellationToken ct)
    { Calls.Add((nameof(FindBySetupTokenHashAsync), hash, ct)); return Task.FromResult(Setup?.SetupTokenHash == hash ? Setup : null); }
    public Task<int> CountRequestsForAccountAsync(Guid id, DateTimeOffset since, CancellationToken ct)
    { Calls.Add((nameof(CountRequestsForAccountAsync), (id, since), ct)); return Task.FromResult(AccountCount); }
    public Task<int> CountRequestsForIpAsync(string ip, DateTimeOffset since, CancellationToken ct)
    { Calls.Add((nameof(CountRequestsForIpAsync), (ip, since), ct)); return Task.FromResult(IpCount); }
    public void AddChallenge(RetailerActivationChallenge challenge) { AddedChallenges.Add(challenge); trace.Add("AddChallenge"); }
    public void AddCredential(UserCredential credential) => AddedCredentials.Add(credential);
    internal Action? AfterSave;
    public Task SaveChangesAsync(CancellationToken ct)
    { Calls.Add((nameof(SaveChangesAsync), null, ct)); SaveTokens.Add(ct); trace.Add("Save"); if (SaveFailure is not null) throw SaveFailure; AfterSave?.Invoke(); return Task.CompletedTask; }
}

internal sealed class ActivationDelivery(List<string> trace) : ITransactionalEmailSender, ISmsSender
{
    internal List<(string Address, string Name, string Code, RetailerOtpPolicy Policy, CancellationToken Token)> EmailCalls { get; } = [];
    internal List<(string Phone, string Code, RetailerOtpPolicy Policy, CancellationToken Token)> SmsCalls { get; } = [];
    internal Exception? EmailFailure { get; set; }
    internal Exception? SmsFailure { get; set; }
    public Task SendRetailerActivationOtpAsync(string email, string name, string otp, RetailerOtpPolicy policy, CancellationToken ct)
    { EmailCalls.Add((email, name, otp, policy, ct)); trace.Add("Email"); if (EmailFailure is not null) throw EmailFailure; return Task.CompletedTask; }
    public Task SendRetailerActivationOtpAsync(string phone, string otp, RetailerOtpPolicy policy, CancellationToken ct)
    { SmsCalls.Add((phone, otp, policy, ct)); trace.Add("Sms"); if (SmsFailure is not null) throw SmsFailure; return Task.CompletedTask; }
    public Task SendRetailerActivationOtpAsync(string email, string name, string otp, CancellationToken ct) => throw new InvalidOperationException("The policy-aware email overload is required.");
    public Task SendRetailerActivationOtpAsync(string phone, string otp, CancellationToken ct) => throw new InvalidOperationException("The policy-aware SMS overload is required.");
    public Task SendRetailerAccountCreatedAsync(RetailerAccountCreatedEmail email, CancellationToken ct) => throw new InvalidOperationException("Unexpected account-created email.");
    public Task SendPasswordResetAsync(string email, string name, string link, int minutes, CancellationToken ct) => throw new InvalidOperationException("Unexpected password reset email.");
    public Task SendPasswordSecurityAsync(PasswordSecurityEmail email, CancellationToken ct) => throw new InvalidOperationException("Unexpected security email.");
}

internal sealed class ActivationTokens : IIdentityTokenProvider
{
    internal static readonly string OtpHash = new('A', 64);
    internal static readonly string SetupHash = new('C', 64);
    internal string ExpectedCode { get; set; } = "123456";
    internal bool AcceptAnyOtp { get; set; }
    internal List<string> HashCalls { get; } = [];
    internal int Generated { get; private set; }
    public string GenerateOpaqueToken() { Generated++; return "setup-value"; }
    public string HashOpaqueToken(string value)
    { HashCalls.Add(value); return value == "setup-value" ? SetupHash : AcceptAnyOtp || value == $"{ActivationFixture.UserId:N}:{ExpectedCode}" ? OtpHash : new string('B', 64); }
    public IssuedAccessToken CreateAccessToken(UserAccount user, IdentityScope scope, DateTimeOffset at) => throw new InvalidOperationException("No chained login is allowed in this fixture.");
    public TimeSpan RefreshTokenLifetime => throw new InvalidOperationException("No chained token issuance is allowed.");
}

internal sealed class ActivationPasswords : IPasswordHasher
{
    internal List<string> HashCalls { get; } = [];
    internal Exception? Failure { get; set; }
    public string Hash(string password) { HashCalls.Add(password); if (Failure is not null) throw Failure; return "stored-password-digest"; }
    public bool Verify(string password, string hash) => throw new InvalidOperationException("No chained password login is allowed.");
}
