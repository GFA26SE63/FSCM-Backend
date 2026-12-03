using FSCM.Application.Features.Identity;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;
using System.Text.Json;
using FSCM.Application.Features.WarehouseConfiguration;
using FSCM.UnitTests.WarehouseConfiguration;
using Microsoft.Extensions.Logging.Abstractions;

namespace FSCM.UnitTests.Identity;

public sealed class IdentityServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 12, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Configured_threshold_and_duration_apply_live_and_only_lock_email_is_sent_at_threshold()
    {
        var config = new WarehouseConfigurationServiceTests.InMemoryStore();
        var row = new SystemConfiguration { ConfigKey = PasswordSecurityPolicy.Key, IsActive = true,
            ConfigValue = JsonSerializer.Serialize(new PasswordSecurityPolicy { MaxFailedAttempts = 2, LockoutMinutes = 7 }, EmailTemplates.JsonOptions) };
        config.Configurations.Add(row);
        var sender = new SecurityEmailSender();
        var security = new PasswordSecurityService(config, sender, NullLogger<PasswordSecurityService>.Instance);
        var fixture = new IdentityFixture(security);
        var user = fixture.AddActiveUser(SystemRoles.Retailer, "security@fscm.local", "Correct#Pass1");
        for (var i = 0; i < 2; i++)
            await Assert.ThrowsAsync<IdentityOperationException>(() => fixture.Service.LoginAsync(user.Email, "wrong", null, default));
        Assert.Equal(Now.AddMinutes(7), fixture.Store.Credentials.Single().LockoutEndAt);
        Assert.Null(sender.Emails[0].LockedUntil);
        Assert.Equal(1, sender.Emails[0].FailedAttempts);
        Assert.Equal(Now.AddMinutes(7), sender.Emails[1].LockedUntil);
        Assert.Equal(2, sender.Emails[1].FailedAttempts);
        await Assert.ThrowsAsync<IdentityOperationException>(() => fixture.Service.LoginAsync(user.Email, "wrong", null, default));
        Assert.Equal(2, sender.Emails.Count);

        // Existing active lockouts retain their expiry when Admin changes the policy.
        row.ConfigValue = JsonSerializer.Serialize(new PasswordSecurityPolicy { MaxFailedAttempts = 1, LockoutMinutes = 3 }, EmailTemplates.JsonOptions);
        await Assert.ThrowsAsync<IdentityOperationException>(() => fixture.Service.LoginAsync(user.Email, "Correct#Pass1", null, default));
        Assert.Equal(Now.AddMinutes(7), fixture.Store.Credentials.Single().LockoutEndAt);
        fixture.Store.Credentials.Single().LockoutEndAt = Now; // exact expiry is unlocked
        await Assert.ThrowsAsync<IdentityOperationException>(() => fixture.Service.LoginAsync(user.Email, "wrong", null, default));
        Assert.Equal(Now.AddMinutes(3), fixture.Store.Credentials.Single().LockoutEndAt);
        Assert.Equal(3, sender.Emails.Count);
    }

    [Theory]
    [InlineData(true, false, 1)]
    [InlineData(false, true, 1)]
    [InlineData(false, false, 0)]
    [InlineData(true, true, 2)]
    public async Task Email_toggles_are_independent_and_provider_failure_preserves_lockout(bool failed, bool locked, int count)
    {
        var config = new WarehouseConfigurationServiceTests.InMemoryStore();
        config.Configurations.Add(new() { ConfigKey = PasswordSecurityPolicy.Key, IsActive = true,
            ConfigValue = JsonSerializer.Serialize(new PasswordSecurityPolicy { MaxFailedAttempts = 2,
                NotifyFailedPassword = failed, NotifyAccountLocked = locked }, EmailTemplates.JsonOptions) });
        var sender = new SecurityEmailSender { Fail = true };
        var fixture = new IdentityFixture(new PasswordSecurityService(config, sender, NullLogger<PasswordSecurityService>.Instance));
        var user = fixture.AddActiveUser(SystemRoles.Retailer, "provider@fscm.local", "Correct#Pass1");
        for (var i = 0; i < 2; i++)
        {
            var error = await Assert.ThrowsAsync<IdentityOperationException>(() => fixture.Service.LoginAsync(user.Email, "wrong", null, default));
            Assert.Equal("invalid_credentials", error.Code);
        }
        Assert.Equal(count, sender.Emails.Count);
        Assert.Equal(Now.AddMinutes(15), fixture.Store.Credentials.Single().LockoutEndAt);
    }

    [Fact]
    public async Task Successful_login_clears_failures_and_unknown_accounts_never_send_security_email()
    {
        var sender = new SecurityEmailSender();
        var fixture = new IdentityFixture(new PasswordSecurityService(new WarehouseConfigurationServiceTests.InMemoryStore(),
            sender, NullLogger<PasswordSecurityService>.Instance));
        var user = fixture.AddActiveUser(SystemRoles.Retailer, "reset-counter@fscm.local", "Correct#Pass1");
        await Assert.ThrowsAsync<IdentityOperationException>(() => fixture.Service.LoginAsync("unknown@fscm.local", "wrong", null, default));
        Assert.Empty(sender.Emails);
        await Assert.ThrowsAsync<IdentityOperationException>(() => fixture.Service.LoginAsync(user.Email, "wrong", null, default));
        await fixture.Service.LoginAsync(user.Email, "Correct#Pass1", null, default);
        Assert.Equal(0, fixture.Store.Credentials.Single().FailedLoginCount);
        Assert.Single(sender.Emails);
    }

    private sealed class SecurityEmailSender : ITransactionalEmailSender
    {
        public List<PasswordSecurityEmail> Emails { get; } = [];
        public bool Fail { get; init; }
        public Task SendPasswordSecurityAsync(PasswordSecurityEmail email, CancellationToken ct)
        {
            Emails.Add(email);
            if (Fail) throw new HttpRequestException("Provider unavailable");
            return Task.CompletedTask;
        }
        public Task SendRetailerActivationOtpAsync(string email, string name, string otp, CancellationToken ct) => throw new NotSupportedException();
        public Task SendRetailerAccountCreatedAsync(RetailerAccountCreatedEmail email, CancellationToken ct) => throw new NotSupportedException();
        public Task SendPasswordResetAsync(string email, string name, string link, int minutes, CancellationToken ct) => throw new NotSupportedException();
    }

    [Theory]
    [InlineData(SystemRoles.WarehouseKeeper)]
    [InlineData(SystemRoles.SalesManager)]
    public async Task Region_grants_can_be_added_and_revoked_for_scoped_management_roles(string role)
    {
        var fixture = new IdentityFixture();
        var user = fixture.AddActiveUser(role, "region-scope@fscm.local", "Correct#Pass1");
        var region = Guid.NewGuid(); fixture.Store.Regions.Add(region);
        await fixture.Service.AssignRegionAsync(user.Id, region, Guid.NewGuid(), default);
        Assert.True(Assert.Single(fixture.Store.RegionAssignments).IsActive);
        await fixture.Service.UnassignRegionAsync(user.Id, region, Guid.NewGuid(), default);
        Assert.False(Assert.Single(fixture.Store.RegionAssignments).IsActive);
    }

    [Theory]
    [InlineData(SystemRoles.Sales)]
    [InlineData(SystemRoles.Retailer)]
    [InlineData(SystemRoles.Operator)]
    public async Task Direct_region_grants_do_not_expand_other_roles(string role)
    {
        var fixture = new IdentityFixture();
        var user = fixture.AddActiveUser(role, "region-scope@fscm.local", "Correct#Pass1");
        var region = Guid.NewGuid(); fixture.Store.Regions.Add(region);
        await Assert.ThrowsAsync<IdentityOperationException>(() => fixture.Service.AssignRegionAsync(user.Id, region, Guid.NewGuid(), default));
        Assert.Empty(fixture.Store.RegionAssignments);
    }

    [Fact]
    public async Task Login_issues_tokens_and_includes_current_scope()
    {
        var fixture = new IdentityFixture();
        var user = fixture.AddActiveUser(SystemRoles.Sales, "sales@fscm.local", "Correct#Pass1");
        fixture.Store.Scopes[user.Id] = new IdentityScope(
            [Guid.Parse("10000000-0000-0000-0000-000000000001")],
            [Guid.Parse("15000000-0000-0000-0000-000000000001")],
            [Guid.Parse("20000000-0000-0000-0000-000000000001")],
            [Guid.Parse("30000000-0000-0000-0000-000000000001")]);

        var result = await fixture.Service.LoginAsync(
            "SALES@FSCM.LOCAL",
            "Correct#Pass1",
            "127.0.0.1",
            CancellationToken.None);

        Assert.Equal("access-token", result.AccessToken);
        Assert.Equal(user.Id, result.User.Id);
        Assert.Single(result.User.Scope.WarehouseIds);
        Assert.Single(fixture.Store.RefreshTokens);
        Assert.Equal("hash:opaque-token-1", fixture.Store.RefreshTokens[0].TokenHash);
    }

    [Fact]
    public async Task Login_accepts_phone_as_the_identifier()
    {
        var fixture = new IdentityFixture();
        var user = fixture.AddActiveUser(SystemRoles.Retailer, "retailer@fscm.local", "Correct#Pass1");
        user.Phone = "0901234567";

        var result = await fixture.Service.LoginAsync("0901234567", "Correct#Pass1", null, default);

        Assert.Equal(user.Id, result.User.Id);
    }

    [Fact]
    public async Task Login_locks_account_after_five_failed_attempts()
    {
        var fixture = new IdentityFixture();
        var user = fixture.AddActiveUser(SystemRoles.Operator, "operator@fscm.local", "Correct#Pass1");

        for (var attempt = 0; attempt < 5; attempt++)
        {
            var exception = await Assert.ThrowsAsync<IdentityOperationException>(() =>
                fixture.Service.LoginAsync(
                    user.Email,
                    "Wrong#Pass12",
                    null,
                    CancellationToken.None));
            Assert.Equal("invalid_credentials", exception.Code);
        }

        var lockedException = await Assert.ThrowsAsync<IdentityOperationException>(() =>
            fixture.Service.LoginAsync(
                user.Email,
                "Correct#Pass1",
                null,
                CancellationToken.None));

        Assert.Equal("account_locked", lockedException.Code);
        Assert.Equal(Now.AddMinutes(15), fixture.Store.Credentials.Single().LockoutEndAt);
    }

    [Fact]
    public async Task Refresh_rotates_the_refresh_token()
    {
        var fixture = new IdentityFixture();
        var user = fixture.AddActiveUser(SystemRoles.Retailer, "retailer@fscm.local", "Correct#Pass1");
        fixture.Store.RefreshTokens.Add(new RefreshToken
        {
            Id = Guid.NewGuid(),
            UserAccountId = user.Id,
            TokenHash = "hash:existing-token",
            CreatedAt = Now.AddDays(-1),
            ExpiresAt = Now.AddDays(1)
        });

        var result = await fixture.Service.RefreshAsync(
            "existing-token",
            "127.0.0.1",
            CancellationToken.None);

        var oldToken = fixture.Store.RefreshTokens.Single(token => token.TokenHash == "hash:existing-token");
        Assert.Equal(Now, oldToken.RevokedAt);
        Assert.NotNull(oldToken.ReplacedByTokenId);
        Assert.Equal("opaque-token-1", result.RefreshToken);
        Assert.Equal(2, fixture.Store.RefreshTokens.Count);
    }

    [Fact]
    public async Task User_management_never_creates_or_promotes_admin()
    {
        var fixture = new IdentityFixture();
        var user = fixture.AddActiveUser(SystemRoles.Sales, "sales@fscm.local", "Correct#Pass1");

        var createException = await Assert.ThrowsAsync<IdentityOperationException>(() =>
            fixture.Service.CreateUserAsync(
                "another@fscm.local",
                "Another User",
                SystemRoles.Admin,
                "0901234567",
                "Correct#Pass1",
                Guid.NewGuid(),
                CancellationToken.None));
        var promoteException = await Assert.ThrowsAsync<IdentityOperationException>(() =>
            fixture.Service.UpdateRoleAsync(
                user.Id,
                SystemRoles.Admin,
                Guid.NewGuid(),
                CancellationToken.None));

        Assert.Equal("forbidden", createException.Code);
        Assert.Equal("forbidden", promoteException.Code);
        Assert.Single(fixture.Store.Users);
    }

    [Fact]
    public async Task Admin_created_account_has_phone_password_and_supports_both_login_methods()
    {
        var fixture = new IdentityFixture();

        var created = await fixture.Service.CreateUserAsync(
            "new.sales@fscm.local",
            "New Sales",
            SystemRoles.Sales,
            "0901234567",
            "Correct#Pass1",
            Guid.NewGuid(),
            CancellationToken.None);

        var user = Assert.Single(fixture.Store.Users);
        Assert.Equal("0901234567", user.Phone);
        Assert.True(user.IsActive);
        Assert.Equal(IdentityProviders.Local, user.IdentityProvider);
        Assert.Null(created.ActivationToken);
        Assert.True(fixture.PasswordHasher.Verify(
            "Correct#Pass1",
            Assert.Single(fixture.Store.Credentials).PasswordHash));

        var passwordLogin = await fixture.Service.LoginAsync(
            user.Email,
            "Correct#Pass1",
            null,
            CancellationToken.None);
        var googleLogin = await fixture.Service.ExchangeGoogleAsync(
            new GoogleIdentity("new-sales-google", user.Email),
            null,
            CancellationToken.None);

        Assert.Equal(user.Id, passwordLogin.User.Id);
        Assert.Equal(user.Id, googleLogin.User.Id);
    }

    [Fact]
    public async Task Retailer_account_is_inactive_and_has_no_password_until_otp_activation()
    {
        var fixture = new IdentityFixture();

        var created = await fixture.Service.CreateUserAsync(
            "retailer@fscm.local",
            "Retailer Owner",
            SystemRoles.Retailer,
            "0901234567",
            "ignored-by-activation",
            Guid.NewGuid(),
            CancellationToken.None);

        var user = Assert.Single(fixture.Store.Users);
        Assert.Equal(created.UserId, user.Id);
        Assert.False(user.IsActive);
        Assert.Empty(fixture.Store.Credentials);
        Assert.Contains(fixture.Store.AuditLogs, audit => audit.Action == "Created");
    }

    [Fact]
    public async Task Google_exchange_links_only_preprovisioned_google_account_and_issues_internal_tokens()
    {
        var fixture = new IdentityFixture();
        var user = fixture.AddActiveUser(
            SystemRoles.Operator,
            "portal@fscm.local",
            "Correct#Pass1",
            IdentityProviders.Google);
        user.GoogleSubject = null;
        fixture.Store.Credentials.RemoveAll(credential => credential.UserAccountId == user.Id);

        var result = await fixture.Service.ExchangeGoogleAsync(
            new GoogleIdentity("google-subject-123", "PORTAL@FSCM.LOCAL"),
            "127.0.0.1",
            CancellationToken.None);

        Assert.Equal(user.Id, result.User.Id);
        Assert.Equal("google-subject-123", user.GoogleSubject);
        Assert.Equal("access-token", result.AccessToken);
        Assert.Single(fixture.Store.RefreshTokens);
        Assert.Contains(fixture.Store.AuditLogs, audit => audit.Action == "GoogleIdentityLinked");

        var refreshed = await fixture.Service.RefreshAsync(
            result.RefreshToken,
            "127.0.0.1",
            CancellationToken.None);
        Assert.Equal(user.Id, refreshed.User.Id);
    }

    [Fact]
    public async Task Google_exchange_links_local_account_and_keeps_password_login_available()
    {
        var fixture = new IdentityFixture();
        var user = fixture.AddActiveUser(SystemRoles.Sales, "mobile@fscm.local", "Correct#Pass1");

        var googleResult = await fixture.Service.ExchangeGoogleAsync(
            new GoogleIdentity("google-subject-456", "MOBILE@FSCM.LOCAL"),
            null,
            CancellationToken.None);
        var localResult = await fixture.Service.LoginAsync(
            "mobile@fscm.local",
            "Correct#Pass1",
            null,
            CancellationToken.None);

        Assert.Equal(user.Id, googleResult.User.Id);
        Assert.Equal(user.Id, localResult.User.Id);
        Assert.Equal("google-subject-456", user.GoogleSubject);
        Assert.Equal(IdentityProviders.Local, user.IdentityProvider);
        Assert.Equal(2, fixture.Store.RefreshTokens.Count);
        Assert.Contains(fixture.Store.AuditLogs, audit => audit.Action == "GoogleIdentityLinked");
    }

    [Fact]
    public async Task Google_exchange_rejects_relinking_email_to_another_subject()
    {
        var fixture = new IdentityFixture();
        var user = fixture.AddActiveUser(SystemRoles.Sales, "mobile@fscm.local", "Correct#Pass1");
        user.GoogleSubject = "google-subject-original";

        var exception = await Assert.ThrowsAsync<IdentityOperationException>(() =>
            fixture.Service.ExchangeGoogleAsync(
                new GoogleIdentity("google-subject-other", "mobile@fscm.local"),
                null,
                CancellationToken.None));

        Assert.Equal("conflict", exception.Code);
        Assert.Equal("google-subject-original", user.GoogleSubject);
        Assert.Empty(fixture.Store.RefreshTokens);
    }

    [Fact]
    public async Task User_list_is_filtered_and_paged_deterministically()
    {
        var fixture = new IdentityFixture();
        fixture.AddActiveUser(SystemRoles.Operator, "operator2@fscm.local", "Correct#Pass1");
        fixture.AddActiveUser(SystemRoles.Sales, "sales2@fscm.local", "Correct#Pass1");

        var result = await fixture.Service.ListUsersAsync(
            new UserListQuery(null, SystemRoles.Sales, true, 1, 20),
            CancellationToken.None);

        Assert.Single(result.Items);
        Assert.Equal(SystemRoles.Sales, result.Items.Single().Role);
        Assert.Equal(1, result.TotalCount);
    }

    [Fact]
    public async Task Locking_an_account_requires_a_reason()
    {
        var fixture = new IdentityFixture();
        var user = fixture.AddActiveUser(SystemRoles.Sales, "sales@fscm.local", "Correct#Pass1");

        var exception = await Assert.ThrowsAsync<IdentityOperationException>(() =>
            fixture.Service.SetActiveStatusAsync(user.Id, false, "  ", Guid.NewGuid(), CancellationToken.None));

        Assert.Equal("validation_error", exception.Code);
        Assert.True(user.IsActive);
        Assert.Empty(fixture.Store.AuditLogs);
    }

    [Fact]
    public async Task Locking_an_account_records_trimmed_reason_actor_and_timestamp_in_audit_history()
    {
        var fixture = new IdentityFixture();
        var user = fixture.AddActiveUser(SystemRoles.Sales, "sales@fscm.local", "Correct#Pass1");
        var actorUserId = Guid.NewGuid();

        await fixture.Service.SetActiveStatusAsync(
            user.Id, false, "  Vi phạm chính sách sử dụng.  ", actorUserId, CancellationToken.None);

        var audit = Assert.Single(fixture.Store.AuditLogs);
        Assert.False(user.IsActive);
        Assert.Equal("Deactivated", audit.Action);
        Assert.Equal("Vi phạm chính sách sử dụng.", audit.Reason);
        Assert.Equal(actorUserId, audit.UserAccountId);
        Assert.Equal(Now, audit.CreatedAt);
        Assert.Equal(user.Id, audit.EntityId);
    }

    [Fact]
    public async Task Activating_an_account_does_not_require_a_lock_reason()
    {
        var fixture = new IdentityFixture();
        var user = fixture.AddActiveUser(SystemRoles.Sales, "sales@fscm.local", "Correct#Pass1");
        user.IsActive = false;

        await fixture.Service.SetActiveStatusAsync(user.Id, true, null, Guid.NewGuid(), CancellationToken.None);

        Assert.True(user.IsActive);
        Assert.Null(Assert.Single(fixture.Store.AuditLogs).Reason);
    }

    [Fact]
    public async Task Creating_an_account_with_an_existing_phone_is_rejected_before_staging_any_writes()
    {
        var f = new IdentityFixture();
        var existing = f.AddActiveUser(SystemRoles.Sales, "existing@fscm.local", "Correct#Pass1"); existing.Phone = "0901234567";
        var error = await Assert.ThrowsAsync<IdentityOperationException>(() => f.Service.CreateUserAsync("other@fscm.local", "Other Sales", SystemRoles.Sales, " 0901234567 ", "Correct#Pass1", Guid.NewGuid(), default));
        Assert.Equal("conflict", error.Code); Assert.Single(f.Store.Users); Assert.Single(f.Store.Credentials);
    }

    [Fact]
    public async Task Phone_validation_rejects_non_ASCII_digits()
    {
        var f = new IdentityFixture();
        await Assert.ThrowsAsync<IdentityOperationException>(() => f.Service.CreateUserAsync("other@fscm.local", "Other Sales", SystemRoles.Sales, "090123456٧", "Correct#Pass1", Guid.NewGuid(), default));
        Assert.Empty(f.Store.Users);
    }

    [Fact]
    public async Task Password_reset_issues_a_ticket_for_an_active_local_account()
    {
        var f = new IdentityFixture();
        f.AddActiveUser(SystemRoles.Sales, "sales@fscm.local", "Correct#Pass1");

        var ticket = await f.Service.RequestPasswordResetAsync(" SALES@fscm.local ", TimeSpan.FromSeconds(60), TimeSpan.FromMinutes(45), default);

        Assert.NotNull(ticket);
        Assert.Equal("sales@fscm.local", ticket.Email);
        Assert.Equal("Test User", ticket.FullName);
        Assert.Equal(45, ticket.LifetimeMinutes);
        Assert.Equal(Now.AddMinutes(45), f.Store.AccountTokens[0].ExpiresAt);
        Assert.Equal($"hash:{ticket.RawToken}", Assert.Single(f.Store.AccountTokens).TokenHash);
    }

    [Fact]
    public async Task Password_reset_is_not_issued_for_google_accounts()
    {
        var f = new IdentityFixture();
        f.AddActiveUser(SystemRoles.Sales, "google@fscm.local", "Correct#Pass1", IdentityProviders.Google);

        Assert.Null(await f.Service.RequestPasswordResetAsync("google@fscm.local", TimeSpan.FromSeconds(60), TimeSpan.FromMinutes(45), default));
        Assert.Empty(f.Store.AccountTokens);
    }

    [Theory]
    [InlineData(59, false)]
    [InlineData(60, true)]
    public async Task Password_reset_respects_the_resend_cooldown(int secondsSinceLastRequest, bool issued)
    {
        var f = new IdentityFixture();
        var user = f.AddActiveUser(SystemRoles.Sales, "sales@fscm.local", "Correct#Pass1");
        f.Store.AccountTokens.Add(new AccountToken
        {
            Id = Guid.NewGuid(), UserAccountId = user.Id, Purpose = AccountTokenPurposes.PasswordReset,
            TokenHash = "hash:old", CreatedAt = Now.AddSeconds(-secondsSinceLastRequest), ExpiresAt = Now.AddMinutes(30)
        });

        var ticket = await f.Service.RequestPasswordResetAsync("sales@fscm.local", TimeSpan.FromSeconds(60), TimeSpan.FromMinutes(45), default);

        Assert.Equal(issued, ticket is not null);
        Assert.Equal(issued ? 2 : 1, f.Store.AccountTokens.Count);
    }

    [Fact]
    public async Task Password_reset_token_sets_a_new_password_once()
    {
        var f = new IdentityFixture();
        f.AddActiveUser(SystemRoles.Sales, "sales@fscm.local", "Correct#Pass1");
        var ticket = await f.Service.RequestPasswordResetAsync("sales@fscm.local", TimeSpan.FromSeconds(60), TimeSpan.FromMinutes(45), default);

        await f.Service.ResetPasswordAsync(ticket!.RawToken, "Another#Pass2", default);

        Assert.Equal("hash:Another#Pass2", Assert.Single(f.Store.Credentials).PasswordHash);
        await Assert.ThrowsAsync<IdentityOperationException>(() => f.Service.ResetPasswordAsync(ticket.RawToken, "Third#Pass3xx", default));
    }

    private sealed class IdentityFixture
    {
        public IdentityFixture(PasswordSecurityService? security = null)
        {
            Store = new InMemoryIdentityStore();
            PasswordHasher = new TestPasswordHasher();
            Service = new IdentityService(
                Store,
                PasswordHasher,
                new TestTokenProvider(),
                new TestTimeProvider(Now), security);
        }

        public InMemoryIdentityStore Store { get; }

        public TestPasswordHasher PasswordHasher { get; }

        public IdentityService Service { get; }

        public UserAccount AddActiveUser(
            string role,
            string email,
            string password,
            string identityProvider = IdentityProviders.Local)
        {
            var user = new UserAccount
            {
                Id = Guid.NewGuid(),
                IdentityProvider = identityProvider,
                Email = email,
                FullName = "Test User",
                Role = role,
                IsActive = true,
                CreatedAt = Now,
                UpdatedAt = Now
            };
            Store.Users.Add(user);
            Store.Credentials.Add(new UserCredential
            {
                Id = Guid.NewGuid(),
                UserAccountId = user.Id,
                PasswordHash = PasswordHasher.Hash(password),
                CreatedAt = Now,
                UpdatedAt = Now
            });
            return user;
        }
    }

    private sealed class TestPasswordHasher : IPasswordHasher
    {
        public string Hash(string password) => $"hash:{password}";

        public bool Verify(string password, string passwordHash) => passwordHash == Hash(password);
    }

    private sealed class TestTokenProvider : IIdentityTokenProvider
    {
        private int sequence;

        public TimeSpan RefreshTokenLifetime => TimeSpan.FromDays(30);

        public string GenerateOpaqueToken() => $"opaque-token-{++sequence}";

        public string HashOpaqueToken(string token) => $"hash:{token}";

        public IssuedAccessToken CreateAccessToken(
            UserAccount user,
            IdentityScope scope,
            DateTimeOffset issuedAt) =>
            new("access-token", issuedAt.AddHours(1));
    }

    private sealed class TestTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class InMemoryIdentityStore : IIdentityStore
    {
        public List<UserAccount> Users { get; } = [];
        public List<UserCredential> Credentials { get; } = [];
        public List<RefreshToken> RefreshTokens { get; } = [];
        public List<AccountToken> AccountTokens { get; } = [];
        public List<UserWarehouseAssignment> WarehouseAssignments { get; } = [];
        public List<SalesGroupMember> SalesGroupMemberships { get; } = [];
        public List<UserRegionAssignment> RegionAssignments { get; } = [];
        public List<Retailer> Retailers { get; } = [];
        public List<AuditLog> AuditLogs { get; } = [];
        public HashSet<Guid> Warehouses { get; } = [];
        public HashSet<Guid> SalesGroups { get; } = [];
        public HashSet<Guid> Regions { get; } = [];
        public Dictionary<Guid, IdentityScope> Scopes { get; } = [];

        public Task<UserAccount?> FindUserByEmailAsync(
            string normalizedEmail,
            CancellationToken cancellationToken) =>
            Task.FromResult(Users.SingleOrDefault(user => user.Email == normalizedEmail));

        public Task<UserAccount?> FindUserByPhoneAsync(
            string normalizedPhone,
            CancellationToken cancellationToken) =>
            Task.FromResult(Users.SingleOrDefault(user => user.Phone == normalizedPhone));

        public Task<UserAccount?> FindUserByIdAsync(Guid userId, CancellationToken cancellationToken) =>
            Task.FromResult(Users.SingleOrDefault(user => user.Id == userId));

        public Task<UserAccount?> FindUserByGoogleSubjectAsync(
            string googleSubject,
            CancellationToken cancellationToken) =>
            Task.FromResult(Users.SingleOrDefault(user => user.GoogleSubject == googleSubject));

        public Task<(IReadOnlyCollection<UserAccount> Items, int TotalCount)> ListUsersAsync(
            UserListQuery query,
            CancellationToken cancellationToken)
        {
            var users = Users.AsEnumerable();
            if (!string.IsNullOrWhiteSpace(query.Search))
                users = users.Where(user => user.Email.Contains(query.Search, StringComparison.OrdinalIgnoreCase) ||
                    user.FullName.Contains(query.Search, StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrWhiteSpace(query.Role))
                users = users.Where(user => user.Role == query.Role);
            if (query.IsActive.HasValue)
                users = users.Where(user => user.IsActive == query.IsActive.Value);
            if (query.TemporarilyLocked is { } locked)
                users = users.Where(user => Credentials.Any(c => c.UserAccountId == user.Id && c.LockoutEndAt > query.LockoutAsOf) == locked);
            var ordered = users.OrderBy(user => user.FullName).ThenBy(user => user.Email).ToArray();
            return Task.FromResult<(IReadOnlyCollection<UserAccount>, int)>(
                (ordered.Skip((query.Page - 1) * query.PageSize).Take(query.PageSize).ToArray(), ordered.Length));
        }

        public Task<UserCredential?> FindCredentialAsync(Guid userId, CancellationToken cancellationToken) =>
            Task.FromResult(Credentials.SingleOrDefault(credential => credential.UserAccountId == userId));

        public Task<RefreshToken?> FindRefreshTokenAsync(
            string tokenHash,
            CancellationToken cancellationToken) =>
            Task.FromResult(RefreshTokens.SingleOrDefault(token => token.TokenHash == tokenHash));

        public Task<AccountToken?> FindAccountTokenAsync(
            string tokenHash,
            string purpose,
            CancellationToken cancellationToken) =>
            Task.FromResult(AccountTokens.SingleOrDefault(
                token => token.TokenHash == tokenHash && token.Purpose == purpose));

        public Task<DateTimeOffset?> FindLatestAccountTokenCreatedAtAsync(
            Guid userId,
            string purpose,
            CancellationToken cancellationToken) =>
            Task.FromResult(AccountTokens
                .Where(token => token.UserAccountId == userId && token.Purpose == purpose)
                .Max(token => (DateTimeOffset?)token.CreatedAt));

        public Task<IdentityScope> GetScopeAsync(Guid userId, CancellationToken cancellationToken) =>
            Task.FromResult(Scopes.GetValueOrDefault(userId, IdentityScope.Empty));

        public Task<IdentityScopeLabels> GetScopeLabelsAsync(IdentityScope scope, CancellationToken cancellationToken) =>
            Task.FromResult(IdentityScopeLabels.Empty);

        public Task<bool> WarehouseExistsAsync(Guid warehouseId, CancellationToken cancellationToken) =>
            Task.FromResult(Warehouses.Contains(warehouseId));

        public Task<bool> SalesGroupExistsAsync(Guid salesGroupId, CancellationToken cancellationToken) =>
            Task.FromResult(SalesGroups.Contains(salesGroupId));

        public Task<bool> RegionExistsAsync(Guid regionId, CancellationToken cancellationToken) =>
            Task.FromResult(Regions.Contains(regionId));

        public Task<Retailer?> FindRetailerAsync(Guid retailerId, CancellationToken cancellationToken) =>
            Task.FromResult(Retailers.SingleOrDefault(retailer => retailer.Id == retailerId));

        public Task<Retailer?> FindRetailerByUserIdAsync(Guid userId, CancellationToken cancellationToken) =>
            Task.FromResult(Retailers.SingleOrDefault(retailer => retailer.UserAccountId == userId));

        public Task<UserWarehouseAssignment?> FindWarehouseAssignmentAsync(
            Guid userId,
            Guid warehouseId,
            CancellationToken cancellationToken) =>
            Task.FromResult(WarehouseAssignments.SingleOrDefault(
                assignment => assignment.UserAccountId == userId && assignment.WarehouseId == warehouseId));

        public Task<SalesGroupMember?> FindSalesGroupMembershipAsync(
            Guid userId,
            Guid salesGroupId,
            CancellationToken cancellationToken) =>
            Task.FromResult(SalesGroupMemberships.SingleOrDefault(
                membership => membership.UserAccountId == userId &&
                    membership.SalesGroupId == salesGroupId &&
                    membership.IsActive));

        public Task<IReadOnlyCollection<SalesGroupMember>> ListActiveSalesGroupMembershipsAsync(
            Guid userId,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyCollection<SalesGroupMember>>(SalesGroupMemberships
                .Where(membership => membership.UserAccountId == userId && membership.IsActive)
                .ToArray());

        public Task<UserRegionAssignment?> FindRegionAssignmentAsync(
            Guid userId,
            Guid regionId,
            CancellationToken cancellationToken) =>
            Task.FromResult(RegionAssignments.SingleOrDefault(
                assignment => assignment.UserAccountId == userId && assignment.RegionId == regionId));

        public Task<IReadOnlyCollection<RefreshToken>> GetActiveRefreshTokensAsync(
            Guid userId,
            DateTimeOffset now,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyCollection<RefreshToken>>(RefreshTokens
                .Where(token => token.UserAccountId == userId && token.RevokedAt is null && token.ExpiresAt > now)
                .ToArray());

        public Task<IReadOnlyCollection<string>> GetRolePermissionsAsync(string role, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyCollection<string>>(
                role == SystemRoles.Admin
                    ? SystemScreenKeys.All
                    : Array.Empty<string>());

        public Task<bool> RoleExistsAsync(string role, CancellationToken cancellationToken) =>
            Task.FromResult(SystemRoles.All.Contains(role));

        public void AddUser(UserAccount user) => Users.Add(user);
        public void AddCredential(UserCredential credential) => Credentials.Add(credential);
        public void AddRefreshToken(RefreshToken refreshToken) => RefreshTokens.Add(refreshToken);
        public void AddAccountToken(AccountToken accountToken) => AccountTokens.Add(accountToken);
        public void AddWarehouseAssignment(UserWarehouseAssignment assignment) => WarehouseAssignments.Add(assignment);
        public void AddSalesGroupMembership(SalesGroupMember membership) => SalesGroupMemberships.Add(membership);
        public void AddRegionAssignment(UserRegionAssignment assignment) => RegionAssignments.Add(assignment);
        public void AddAuditLog(AuditLog auditLog) => AuditLogs.Add(auditLog);
        public Task SaveChangesAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
