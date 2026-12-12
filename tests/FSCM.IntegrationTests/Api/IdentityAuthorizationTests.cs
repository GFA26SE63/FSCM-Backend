extern alias WarehouseApi;
using WarehouseProgram = WarehouseApi::Program;

using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using FSCM.Application.Features.Identity;
using FSCM.Application.Features.EntityQueries;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;
using FSCM.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.IdentityModel.Tokens;

namespace FSCM.IntegrationTests.Api;

public sealed class IdentityAuthorizationTests : IClassFixture<IdentityAuthorizationTests.IdentityApiFactory>
{
    private readonly IdentityApiFactory factory;

    public IdentityAuthorizationTests(IdentityApiFactory factory) => this.factory = factory;

    [Fact]
    public async Task Users_endpoint_requires_authentication_role_and_current_active_account()
    {
        using var client = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/users")).StatusCode);

        client.DefaultRequestHeaders.Authorization = Bearer(factory.CreateToken(factory.Sales));
        var salesResponse = await client.GetAsync("/api/v1/users");
        Assert.True(salesResponse.StatusCode == HttpStatusCode.Forbidden,
            $"Expected Forbidden but received {salesResponse.StatusCode}: " +
            string.Join(" | ", salesResponse.Headers.WwwAuthenticate));

        client.DefaultRequestHeaders.Authorization = Bearer(factory.CreateToken(factory.InactiveAdmin));
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/v1/users")).StatusCode);

        client.DefaultRequestHeaders.Authorization = Bearer(factory.CreateToken(factory.Admin));
        var response = await client.GetAsync("/api/v1/users?page=1&pageSize=20");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(4, json.RootElement.GetProperty("totalCount").GetInt32());
    }

    [Fact]
    public async Task GraphQl_legacy_root_queries_are_removed()
    {
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = Bearer(factory.CreateToken(factory.Admin));
        using var content = JsonContent.Create(new
        {
            query = "query { users(page: 1, pageSize: 20) { totalCount items { id email role isActive } } }"
        });

        var response = await client.PostAsync("/graphql", content);
        var responseBody = await response.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var json = JsonDocument.Parse(responseBody);
        Assert.True(json.RootElement.TryGetProperty("errors", out var errors), responseBody);
        Assert.NotEmpty(errors.EnumerateArray());
    }

    [Fact]
    public async Task GraphQl_entities_support_projection_filter_sort_and_client_selected_paging()
    {
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = Bearer(factory.CreateToken(factory.Sales));
        using var content = JsonContent.Create(new
        {
            query = """
                query {
                  entities {
                    products(
                      first: 1
                      where: { sku: { startsWith: "SKU-GQL" } }
                      order: [{ sku: DESC }]) {
                      totalCount
                      nodes { id sku name }
                      pageInfo { hasNextPage endCursor }
                    }
                  }
                }
                """
        });

        var response = await client.PostAsync("/graphql", content);
        var responseBody = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, responseBody);
        var json = JsonDocument.Parse(responseBody);
        Assert.False(json.RootElement.TryGetProperty("errors", out _), responseBody);
        var products = json.RootElement.GetProperty("data").GetProperty("entities").GetProperty("products");
        Assert.Equal(2, products.GetProperty("totalCount").GetInt32());
        Assert.Single(products.GetProperty("nodes").EnumerateArray());
        Assert.True(products.GetProperty("pageInfo").GetProperty("hasNextPage").GetBoolean());
        Assert.Equal(factory.Sales.Id, factory.EntityQueries.LastAccess?.UserId);
        Assert.Equal(SystemRoles.Sales, factory.EntityQueries.LastAccess?.Role);
    }

    [Fact]
    public async Task GraphQl_orders_sort_by_created_date_before_paging_and_apply_filters()
    {
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = Bearer(factory.CreateToken(factory.Admin));
        foreach (var (direction, expected) in new[] { ("ASC", "oldest"), ("DESC", "newest") })
        {
            using var response = await client.PostAsJsonAsync("/graphql", new
            {
                query = $$"""
                    query {
                      entities {
                        salesOrders(first: 1, order: [{ createdAt: {{direction}} }, { id: DESC }],
                          where: { and: [{ source: { eq: "Assisted" } }, { status: { eq: "Completed" } },
                            { createdAt: { gte: "2026-11-28T00:00:00+07:00" } }] }) {
                          totalCount
                          nodes { orderCode createdAt }
                          pageInfo { hasNextPage }
                        }
                      }
                    }
                    """
            });
            var body = await response.Content.ReadAsStringAsync();
            Assert.True(response.StatusCode == HttpStatusCode.OK, body);
            using var json = JsonDocument.Parse(body);
            Assert.False(json.RootElement.TryGetProperty("errors", out _), body);
            var orders = json.RootElement.GetProperty("data").GetProperty("entities").GetProperty("salesOrders");
            Assert.Equal(expected, Assert.Single(orders.GetProperty("nodes").EnumerateArray()).GetProperty("orderCode").GetString());
            Assert.Equal(2, orders.GetProperty("totalCount").GetInt32());
            Assert.True(orders.GetProperty("pageInfo").GetProperty("hasNextPage").GetBoolean());
        }
    }

    [Fact]
    public async Task Password_change_requires_authentication_and_current_password()
    {
        using var isolated = new IdentityApiFactory();
        isolated.SetPassword(isolated.Sales, IdentityApiFactory.LocalPassword);
        using var client = isolated.CreateClient();
        const string verifyPath = "/api/v1/auth/password/change/verify";
        const string changePath = "/api/v1/auth/password/change";
        const string replacement = "Replacement#123";
        using var login = await client.PostAsJsonAsync("/api/v1/auth/login", new
        {
            email = isolated.Sales.Email,
            password = IdentityApiFactory.LocalPassword
        });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        using var session = JsonDocument.Parse(await login.Content.ReadAsStringAsync());
        var refreshToken = session.RootElement.GetProperty("refreshToken").GetString();
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync(verifyPath, new
        {
            currentPassword = IdentityApiFactory.LocalPassword
        })).StatusCode);

        client.DefaultRequestHeaders.Authorization = Bearer(isolated.CreateToken(isolated.Sales));
        for (var attempt = 0; attempt < 4; attempt++)
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(verifyPath, new
            {
                currentPassword = "Wrong#Pass123"
            })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsJsonAsync(verifyPath, new
        {
            currentPassword = IdentityApiFactory.LocalPassword
        })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(changePath, new
        {
            currentPassword = "Wrong#Pass123", newPassword = replacement, confirmPassword = replacement
        })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(changePath, new
        {
            currentPassword = IdentityApiFactory.LocalPassword, newPassword = replacement, confirmPassword = "Other#Pass123"
        })).StatusCode);
        using var change = await client.PostAsJsonAsync(changePath, new
        {
            currentPassword = IdentityApiFactory.LocalPassword, newPassword = replacement, confirmPassword = replacement
        });
        Assert.Equal(HttpStatusCode.OK, change.StatusCode);
        using var renewedSession = JsonDocument.Parse(await change.Content.ReadAsStringAsync());
        var renewedRefreshToken = renewedSession.RootElement.GetProperty("refreshToken").GetString();
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(verifyPath, new
        {
            currentPassword = IdentityApiFactory.LocalPassword
        })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsJsonAsync(verifyPath, new
        {
            currentPassword = replacement
        })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/api/v1/auth/refresh", new
        {
            refreshToken
        })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/v1/auth/refresh", new
        {
            refreshToken = renewedRefreshToken
        })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync(changePath, new
        {
            currentPassword = replacement, newPassword = "Second#Password20", confirmPassword = "Second#Password20"
        })).StatusCode);
    }

    [Fact]
    public async Task Admin_can_lock_with_a_reason_and_can_distinguish_a_temporary_login_lockout()
    {
        using var isolated = new IdentityApiFactory();
        isolated.SetPassword(isolated.WarehouseKeeper, IdentityApiFactory.LocalPassword);
        using var client = isolated.CreateClient();
        var user = isolated.WarehouseKeeper;
        client.DefaultRequestHeaders.Authorization = Bearer(isolated.CreateToken(user));
        for (var attempt = 0; attempt < 5; attempt++)
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/v1/auth/password/change/verify",
                new { currentPassword = "Wrong#Pass123" })).StatusCode);
        Assert.Equal(HttpStatusCode.Locked, (await client.PostAsJsonAsync("/api/v1/auth/password/change/verify",
            new { currentPassword = IdentityApiFactory.LocalPassword })).StatusCode);

        client.DefaultRequestHeaders.Authorization = Bearer(isolated.CreateToken(isolated.Admin));
        using var response = await client.PostAsJsonAsync("/graphql", new
        {
            query = "{ entities { userReads(page: 1, pageSize: 20) { items { id isActive lockedUntil } } } }"
        });
        var body = await response.Content.ReadAsStringAsync();
        using var json = JsonDocument.Parse(body);
        Assert.False(json.RootElement.TryGetProperty("errors", out _), body);
        var keeper = json.RootElement.GetProperty("data").GetProperty("entities").GetProperty("userReads")
            .GetProperty("items").EnumerateArray().Single(item => item.GetProperty("id").GetGuid() == user.Id);
        Assert.True(keeper.GetProperty("isActive").GetBoolean());
        Assert.Equal(JsonValueKind.String, keeper.GetProperty("lockedUntil").ValueKind);

        var statusPath = $"/api/v1/users/{user.Id}/status";
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PatchAsJsonAsync(statusPath, new { isActive = false })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PatchAsJsonAsync(statusPath,
            new { isActive = false, reason = "Bàn giao tài khoản thủ kho" })).StatusCode);
        Assert.False(user.IsActive);
        using var filtered = await client.PostAsJsonAsync("/graphql", new
        {
            query = "{ entities { userReads(temporarilyLocked: true, isActive: false, pageSize: 1) { totalCount items { id isActive lockedUntil } } } }"
        });
        using var filteredJson = JsonDocument.Parse(await filtered.Content.ReadAsStringAsync());
        Assert.False(filteredJson.RootElement.TryGetProperty("errors", out _));
        var filteredPage = filteredJson.RootElement.GetProperty("data").GetProperty("entities").GetProperty("userReads");
        Assert.Equal(1, filteredPage.GetProperty("totalCount").GetInt32());
        Assert.Equal(user.Id, Assert.Single(filteredPage.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());
        Assert.Equal(HttpStatusCode.NoContent, (await client.PatchAsJsonAsync(statusPath, new { isActive = true })).StatusCode);
        client.DefaultRequestHeaders.Authorization = Bearer(isolated.CreateToken(user));
        Assert.Equal(HttpStatusCode.Locked, (await client.PostAsJsonAsync("/api/v1/auth/password/change/verify",
            new { currentPassword = IdentityApiFactory.LocalPassword })).StatusCode);
        var unlockPath = $"/api/v1/users/{user.Id}/login-lockout/unlock";
        var unlock = new { reason = "Hỗ trợ đăng nhập", expectedLockedUntil = keeper.GetProperty("lockedUntil").GetString() };
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(unlockPath, unlock)).StatusCode);
        client.DefaultRequestHeaders.Authorization = Bearer(isolated.CreateToken(isolated.Admin));
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(unlockPath,
            new { reason = " ", unlock.expectedLockedUntil })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsJsonAsync(unlockPath, unlock)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsJsonAsync(unlockPath, unlock)).StatusCode);
        client.DefaultRequestHeaders.Authorization = Bearer(isolated.CreateToken(user));
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsJsonAsync("/api/v1/auth/password/change/verify",
            new { currentPassword = IdentityApiFactory.LocalPassword })).StatusCode);
    }

    [Fact]
    public async Task Territory_routes_and_graphql_enforce_authentication_role_and_guid_contracts()
    {
        using var client = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await client.GetAsync("/api/v1/regions")).StatusCode);

        client.DefaultRequestHeaders.Authorization = Bearer(factory.CreateToken(factory.Sales));
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(
            "/api/v1/regions", new { code = "Q12", name = "Quận 12", description = "Khu vực bán hàng" }))
            .StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PutAsJsonAsync(
            $"/api/v1/territory-assignments/sales/{Guid.NewGuid()}",
            new { destinationSalesGroupId = Guid.NewGuid() })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await client.GetAsync("/api/v1/sales-groups/not-a-guid")).StatusCode);

        var graphQlResponse = await client.PostAsJsonAsync("/graphql", new
        {
            query = "query { entities { regions(first: 1) { totalCount } salesGroups(first: 1) { totalCount } } }"
        });
        var graphQlBody = await graphQlResponse.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, graphQlResponse.StatusCode);
        Assert.False(JsonDocument.Parse(graphQlBody).RootElement.TryGetProperty("errors", out _), graphQlBody);
    }

    [Fact]
    public async Task GraphQl_entities_require_an_authenticated_active_account()
    {
        using var client = factory.CreateClient();
        var response = await client.PostAsJsonAsync("/graphql", new
        {
            query = "query { entities { products(first: 1) { nodes { id } } } }"
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.True(json.RootElement.TryGetProperty("errors", out var errors));
        Assert.NotEmpty(errors.EnumerateArray());
    }

    [Fact]
    public async Task Internal_transfer_public_contracts_are_disabled_for_the_registered_mvp()
    {
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = Bearer(factory.CreateToken(factory.Admin));

        Assert.Equal(HttpStatusCode.NotFound,
            (await client.GetAsync("/api/v1/internal-transfers")).StatusCode);

        using var content = JsonContent.Create(new
        {
            query = "query { internalTransfers(first: 20) { totalCount } }"
        });
        var response = await client.PostAsync("/graphql", content);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.True(json.RootElement.TryGetProperty("errors", out var errors));
        Assert.NotEmpty(errors.EnumerateArray());
    }

    [Fact]
    public async Task Graphql_exposes_shipment_receipt_actual_read_models()
    {
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = Bearer(factory.CreateToken(factory.Admin));
        using var content = JsonContent.Create(new
        {
            query = "query { entities { shipments(first: 1) { totalCount } receiptConfirmations(first: 1) { totalCount nodes { shipmentId status } } receiptConfirmationItems(first: 1) { totalCount nodes { salesOrderLineId receivedQuantity damagedQuantity missingQuantity } } receiptConfirmationQrLabels(first: 1) { totalCount } } }"
        });

        var response = await client.PostAsync("/graphql", content);

        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, body);
        var json = JsonDocument.Parse(body);
        Assert.False(json.RootElement.TryGetProperty("errors", out _));
    }

    [Fact]
    public async Task Local_and_google_login_can_run_in_parallel_for_the_same_account()
    {
        using var client = factory.CreateClient();

        var localResponse = await client.PostAsJsonAsync("/api/v1/auth/login", new
        {
            Email = factory.Admin.Email,
            Password = IdentityApiFactory.LocalPassword
        });
        Assert.Equal(HttpStatusCode.OK, localResponse.StatusCode);

        const string googleSubject = "google-subject-4c45f3a1";
        client.DefaultRequestHeaders.Authorization = Bearer(
            factory.CreateGoogleToken(factory.Admin, googleSubject));
        var googleResponse = await client.PostAsync("/api/v1/auth/google/exchange", null);
        Assert.Equal(HttpStatusCode.OK, googleResponse.StatusCode);
        Assert.Equal(googleSubject, factory.Admin.GoogleSubject);
        Assert.Equal(IdentityProviders.Local, factory.Admin.IdentityProvider);

        client.DefaultRequestHeaders.Authorization = null;
        var secondLocalResponse = await client.PostAsJsonAsync("/api/v1/auth/login", new
        {
            Email = factory.Admin.Email,
            Password = IdentityApiFactory.LocalPassword
        });
        Assert.Equal(HttpStatusCode.OK, secondLocalResponse.StatusCode);
    }

    [Fact]
    public async Task Local_login_accepts_a_phone_identifier()
    {
        using var client = factory.CreateClient();
        var response = await client.PostAsJsonAsync("/api/v1/auth/login", new
        {
            Identifier = factory.Admin.Phone,
            Password = IdentityApiFactory.LocalPassword
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var authentication = await response.Content.ReadFromJsonAsync<AuthenticationResult>();
        Assert.Equal(factory.Admin.Id, authentication!.User.Id);
    }

    [Fact]
    public async Task Mobile_local_login_refresh_logout_and_inactive_account_lifecycle_is_enforced()
    {
        using var client = factory.CreateClient();

        var loginResponse = await client.PostAsJsonAsync("/api/v1/auth/login", new
        {
            Email = factory.Admin.Email,
            Password = IdentityApiFactory.LocalPassword
        });
        Assert.Equal(HttpStatusCode.OK, loginResponse.StatusCode);
        var login = await loginResponse.Content.ReadFromJsonAsync<AuthenticationResult>();
        Assert.NotNull(login);
        Assert.Equal(factory.Admin.Id, login.User.Id);
        Assert.Equal(SystemRoles.Admin, login.User.Role);

        var refreshResponse = await client.PostAsJsonAsync("/api/v1/auth/refresh", new
        {
            login.RefreshToken
        });
        Assert.Equal(HttpStatusCode.OK, refreshResponse.StatusCode);
        var refreshed = await refreshResponse.Content.ReadFromJsonAsync<AuthenticationResult>();
        Assert.NotNull(refreshed);
        Assert.NotEqual(login.RefreshToken, refreshed.RefreshToken);

        var reusedResponse = await client.PostAsJsonAsync("/api/v1/auth/refresh", new
        {
            login.RefreshToken
        });
        Assert.Equal(HttpStatusCode.Unauthorized, reusedResponse.StatusCode);

        var logoutResponse = await client.PostAsJsonAsync("/api/v1/auth/logout", new
        {
            refreshed.RefreshToken
        });
        Assert.Equal(HttpStatusCode.NoContent, logoutResponse.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync(
            "/api/v1/auth/refresh", new { refreshed.RefreshToken })).StatusCode);

        var inactiveResponse = await client.PostAsJsonAsync("/api/v1/auth/login", new
        {
            Email = factory.InactiveAdmin.Email,
            Password = IdentityApiFactory.LocalPassword
        });
        Assert.Equal(HttpStatusCode.Unauthorized, inactiveResponse.StatusCode);
    }

    private static AuthenticationHeaderValue Bearer(string token) => new("Bearer", token);

    public sealed class IdentityApiFactory : WebApplicationFactory<WarehouseProgram>
    {
        private const string Issuer = "FSCM.API.Tests";
        private const string Audience = "FSCM.Clients.Tests";
        private const string GoogleIssuer = "https://accounts.google.com";
        private const string GoogleAudience = "fscm-tests-client.apps.googleusercontent.com";
        private const string Secret = "identity-tests-signing-key-at-least-32-bytes-long";
        public const string LocalPassword = "Correct#Pass1";
        private readonly TestIdentityStore store = new();

        public IdentityApiFactory()
        {
            Admin = AddUser("admin@test.local", SystemRoles.Admin, true);
            Sales = AddUser("sales@test.local", SystemRoles.Sales, true);
            WarehouseKeeper = AddUser("warehouse.keeper@test.local", SystemRoles.WarehouseKeeper, true);
            InactiveAdmin = AddUser("inactive.admin@test.local", SystemRoles.Admin, false);
            EntityQueries.Products.AddRange([
                new Product { Id = Guid.NewGuid(), Sku = "SKU-GQL-001", Name = "Sản phẩm GraphQL 1" },
                new Product { Id = Guid.NewGuid(), Sku = "SKU-GQL-002", Name = "Sản phẩm GraphQL 2" },
                new Product { Id = Guid.NewGuid(), Sku = "OTHER-001", Name = "Sản phẩm khác" }
            ]);
            store.Credentials.Add(new UserCredential
            {
                UserAccountId = Admin.Id,
                PasswordHash = TestPasswordHasher.CreateHash(LocalPassword),
                CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow
            });
            store.Credentials.Add(new UserCredential
            {
                UserAccountId = InactiveAdmin.Id,
                PasswordHash = TestPasswordHasher.CreateHash(LocalPassword),
                CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow
            });
        }

        public UserAccount Admin { get; }
        public UserAccount Sales { get; }
        public UserAccount WarehouseKeeper { get; }
        public UserAccount InactiveAdmin { get; }
        public TestEntityQueryService EntityQueries { get; } = new();

        public UserAccount AddTestUser(string email, string role) => AddUser(email, role, true);
        public void SetPermissions(string role, params string[] permissions) => store.Grants[role] = permissions;
        public void SetPassword(UserAccount user, string password) => store.Credentials.Add(new UserCredential
        {
            UserAccountId = user.Id,
            PasswordHash = TestPasswordHasher.CreateHash(password)
        });

        public string CreateToken(UserAccount user)
        {
            var descriptor = new SecurityTokenDescriptor
            {
                Issuer = Issuer,
                Audience = Audience,
                Subject = new ClaimsIdentity([
                    new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
                    new Claim(ClaimTypes.Role, user.Role),
                    new Claim(ClaimTypes.Email, user.Email)
                ]),
                Expires = DateTime.UtcNow.AddMinutes(10),
                SigningCredentials = new SigningCredentials(
                    new SymmetricSecurityKey(Encoding.UTF8.GetBytes(Secret)),
                    SecurityAlgorithms.HmacSha256)
            };
            var handler = new JwtSecurityTokenHandler();
            return handler.WriteToken(handler.CreateToken(descriptor));
        }

        public string CreateGoogleToken(UserAccount user, string googleSubject)
        {
            var descriptor = new SecurityTokenDescriptor
            {
                Issuer = GoogleIssuer,
                Audience = GoogleAudience,
                Subject = new ClaimsIdentity([
                    new Claim("sub", googleSubject),
                    new Claim("email", user.Email),
                    new Claim("email_verified", "true")
                ]),
                Expires = DateTime.UtcNow.AddMinutes(10),
                SigningCredentials = new SigningCredentials(
                    new SymmetricSecurityKey(Encoding.UTF8.GetBytes(Secret)),
                    SecurityAlgorithms.HmacSha256)
            };
            var handler = new JwtSecurityTokenHandler();
            return handler.WriteToken(handler.CreateToken(descriptor));
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Production");
            // Exercise the same absence of local database configuration as a clean CI checkout.
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(
                new Dictionary<string, string?> { ["ConnectionStrings:DefaultConnection"] = null }));

            builder.UseSetting("ConnectionStrings:DefaultConnection",
                "Host=localhost;Port=5432;Database=fscm_tests;Username=postgres;Password=test_only");
            builder.UseSetting("Jwt:Issuer", Issuer);
            builder.UseSetting("Jwt:Audience", Audience);
            builder.UseSetting("Jwt:Secret", Secret);
            builder.UseSetting("Jwt:AccessTokenExpiryMinutes", "10");
            builder.UseSetting("Jwt:RefreshTokenExpiryDays", "1");
            builder.UseSetting("BackgroundJobs:DateTracker:Enabled", "false");
            builder.UseSetting("BackgroundJobs:AllocationRecovery:Enabled", "false");
            builder.UseSetting("BackgroundJobs:InventoryOutbox:Enabled", "false");
            builder.ConfigureTestServices(services =>
            {
                // API tests replace stores, but controller dependency graphs still require a
                // DbContext registration. CI has no ignored appsettings.json, so production
                // registration may omit it. Keep the fixture independent of local secrets;
                // this context is never migrated or used to provision test data here.
                services.AddDbContext<AppDbContext>(options => options.UseNpgsql(
                    "Host=localhost;Port=5432;Database=fscm_tests;Username=postgres;Password=test_only"));
                // These contract tests replace order stores; real delivery planning is covered by
                // DeliveryWavePostgresTests and must not contact this placeholder database.
                services.RemoveAll<FSCM.Application.Features.DeliveryWaves.IDeliveryPlanCapture>();

                // API contract tests must not run scheduled business mutations on the configured database.
                foreach (var hosted in services.Where(d => d.ServiceType == typeof(Microsoft.Extensions.Hosting.IHostedService) &&
                             d.ImplementationType?.Namespace?.StartsWith("FSCM.", StringComparison.Ordinal) == true).ToArray())
                    services.Remove(hosted);
                services.RemoveAll<IIdentityStore>();
                services.RemoveAll<FSCM.Application.Features.Roles.IRoleStore>();
                services.AddScoped<FSCM.Application.Features.Roles.IRoleStore, ScreenMappingTestStore>();
                services.AddSingleton<IIdentityStore>(store);
                services.RemoveAll<FSCM.Application.Features.WarehouseConfiguration.IWarehouseConfigurationStore>();
                services.AddSingleton<FSCM.Application.Features.WarehouseConfiguration.IWarehouseConfigurationStore>(
                    new S1BMasterDataApiTests.TestWarehouseStore(Admin.Id, WarehouseKeeper));
                services.RemoveAll<ITransactionalEmailSender>();
                services.AddSingleton<ITransactionalEmailSender, TestEmailSender>();
                services.RemoveAll<IIdentityTokenProvider>();
                services.AddSingleton<IIdentityTokenProvider, TestIdentityTokenProvider>();
                services.RemoveAll<IPasswordHasher>();
                services.AddSingleton<IPasswordHasher, TestPasswordHasher>();
                services.RemoveAll<IEntityQueryService>();
                services.AddSingleton<IEntityQueryService>(EntityQueries);
                services.PostConfigure<JwtBearerOptions>(
                    JwtBearerDefaults.AuthenticationScheme,
                    options => options.TokenValidationParameters = new TokenValidationParameters
                    {
                        ValidateIssuer = true,
                        ValidIssuer = Issuer,
                        ValidateAudience = true,
                        ValidAudience = Audience,
                        ValidateIssuerSigningKey = true,
                        IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(Secret)),
                        ValidateLifetime = true,
                        ClockSkew = TimeSpan.Zero
                    });
                services.PostConfigure<JwtBearerOptions>(
                    FSCM.API.Security.AuthenticationSchemes.Google,
                    options =>
                    {
                        options.Authority = null;
                        options.Audience = GoogleAudience;
                        options.TokenValidationParameters = new TokenValidationParameters
                        {
                            ValidateIssuer = true,
                            ValidIssuer = GoogleIssuer,
                            ValidateAudience = true,
                            ValidAudience = GoogleAudience,
                            ValidateIssuerSigningKey = true,
                            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(Secret)),
                            ValidateLifetime = true,
                            ClockSkew = TimeSpan.Zero
                        };
                    });
            });
        }

        private sealed class TestEmailSender : ITransactionalEmailSender
        {
            public Task SendPasswordSecurityAsync(PasswordSecurityEmail email, CancellationToken ct) => Task.CompletedTask;
            public Task SendRetailerActivationOtpAsync(string email, string name, string otp, CancellationToken ct) => Task.CompletedTask;
            public Task SendRetailerAccountCreatedAsync(RetailerAccountCreatedEmail email, CancellationToken ct) => Task.CompletedTask;
            public Task SendPasswordResetAsync(string email, string name, string link, int minutes, CancellationToken ct) => Task.CompletedTask;
        }

        private UserAccount AddUser(string email, string role, bool isActive)
        {
            var now = DateTimeOffset.UtcNow;
            var user = new UserAccount
            {
                Id = Guid.NewGuid(),
                Email = email,
                Phone = $"09000000{store.Users.Count + 10:D2}",
                FullName = email,
                Role = role,
                IdentityProvider = IdentityProviders.Local,
                IsActive = isActive,
                CreatedAt = now,
                UpdatedAt = now
            };
            store.Users.Add(user);
            return user;
        }
    }

    public sealed class TestEntityQueryService : IEntityQueryService
    {
        public List<Product> Products { get; } = [];
        private static readonly SalesOrder[] Orders =
        [
            Order(1, "outside-date", new DateTimeOffset(2026, 11, 27, 16, 0, 0, TimeSpan.Zero)),
            Order(2, "newest", new DateTimeOffset(2026, 11, 30, 1, 0, 0, TimeSpan.Zero)),
            Order(3, "oldest", new DateTimeOffset(2026, 11, 27, 18, 0, 0, TimeSpan.Zero)),
            Order(4, "offline", new DateTimeOffset(2026, 12, 1, 1, 0, 0, TimeSpan.Zero), source: "Offline"),
            Order(5, "cancelled", new DateTimeOffset(2026, 12, 1, 1, 0, 0, TimeSpan.Zero), status: "Cancelled"),
        ];
        public EntityQueryAccess? LastAccess { get; private set; }

        public IQueryable<TEntity> Query<TEntity>(EntityQueryAccess access, bool orderByPrimaryKey = true) where TEntity : class
        {
            LastAccess = access;
            if (typeof(TEntity) == typeof(Product))
                return (IQueryable<TEntity>)(object)Products.AsQueryable();
            if (typeof(TEntity) == typeof(SalesOrder))
                return (IQueryable<TEntity>)(object)(orderByPrimaryKey
                    ? Orders.AsQueryable().OrderBy(order => order.Id)
                    : Orders.AsQueryable());
            return Array.Empty<TEntity>().AsQueryable();
        }

        private static SalesOrder Order(int id, string code, DateTimeOffset createdAt, string source = "Assisted", string status = "Completed") =>
            new() { Id = new Guid(id, 0, 0, new byte[8]), OrderCode = code, CreatedAt = createdAt, Source = source, Status = status };
    }

    private sealed class TestIdentityTokenProvider : IIdentityTokenProvider
    {
        private int tokenSequence;
        public TimeSpan RefreshTokenLifetime => TimeSpan.FromDays(1);
        public string GenerateOpaqueToken() => $"opaque-test-token-{Interlocked.Increment(ref tokenSequence)}";
        public string HashOpaqueToken(string token) => $"hash:{token}";
        public IssuedAccessToken CreateAccessToken(
            UserAccount user,
            IdentityScope scope,
            DateTimeOffset issuedAt) => new("access-test-token", issuedAt.AddMinutes(10));
    }

    private sealed class TestPasswordHasher : IPasswordHasher
    {
        public static string CreateHash(string password) => $"hash:{password}";

        public string Hash(string password) => CreateHash(password);

        public bool Verify(string password, string passwordHash) =>
            passwordHash == CreateHash(password);
    }

    private sealed class TestIdentityStore : IIdentityStore
    {
        // Existing API fixtures exercise domain/role scope with explicit grants.
        // RBAC tests can replace any role's grants, including an empty list.
        public Dictionary<string, string[]> Grants { get; } = SystemRoles.All
            .ToDictionary(role => role, role => SystemRoleGrants.For(role).ToArray());
        public List<UserAccount> Users { get; } = [];
        public List<UserCredential> Credentials { get; } = [];
        public List<RefreshToken> RefreshTokens { get; } = [];

        public Task<UserAccount?> FindUserByEmailAsync(string normalizedEmail, CancellationToken cancellationToken) =>
            Task.FromResult(Users.SingleOrDefault(user => user.Email == normalizedEmail));
        public Task<UserAccount?> FindUserByPhoneAsync(string normalizedPhone, CancellationToken cancellationToken) =>
            Task.FromResult(Users.SingleOrDefault(user => user.Phone == normalizedPhone));
        public Task<UserAccount?> FindUserByIdAsync(Guid userId, CancellationToken cancellationToken) =>
            Task.FromResult(Users.SingleOrDefault(user => user.Id == userId));
        public Task<UserAccount?> FindUserByGoogleSubjectAsync(string googleSubject, CancellationToken cancellationToken) =>
            Task.FromResult(Users.SingleOrDefault(user => user.GoogleSubject == googleSubject));
        public Task<(IReadOnlyCollection<UserAccount> Items, int TotalCount)> ListUsersAsync(
            UserListQuery query, CancellationToken cancellationToken)
        {
            var users = Users.AsEnumerable();
            if (!string.IsNullOrWhiteSpace(query.Role)) users = users.Where(user => user.Role == query.Role);
            if (query.IsActive.HasValue) users = users.Where(user => user.IsActive == query.IsActive.Value);
            if (query.TemporarilyLocked is { } locked)
                users = users.Where(user => Credentials.Any(c => c.UserAccountId == user.Id && c.LockoutEndAt > query.LockoutAsOf) == locked);
            var items = users.OrderBy(user => user.FullName).ThenBy(user => user.Id).ToArray();
            return Task.FromResult<(IReadOnlyCollection<UserAccount>, int)>(
                (items.Skip((query.Page - 1) * query.PageSize).Take(query.PageSize).ToArray(), items.Length));
        }
        public Task<UserCredential?> FindCredentialAsync(Guid userId, CancellationToken cancellationToken) =>
            Task.FromResult(Credentials.SingleOrDefault(credential => credential.UserAccountId == userId));
        public Task<RefreshToken?> FindRefreshTokenAsync(string tokenHash, CancellationToken cancellationToken) =>
            Task.FromResult(RefreshTokens.SingleOrDefault(token => token.TokenHash == tokenHash));
        public Task<AccountToken?> FindAccountTokenAsync(string tokenHash, string purpose, CancellationToken cancellationToken) => Task.FromResult<AccountToken?>(null);
        public Task<IdentityScope> GetScopeAsync(Guid userId, CancellationToken cancellationToken) => Task.FromResult(IdentityScope.Empty);
        public Task<IdentityScopeLabels> GetScopeLabelsAsync(IdentityScope scope, CancellationToken cancellationToken) => Task.FromResult(IdentityScopeLabels.Empty);
        public Task<bool> WarehouseExistsAsync(Guid warehouseId, CancellationToken cancellationToken) => Task.FromResult(false);
        public Task<bool> SalesGroupExistsAsync(Guid salesGroupId, CancellationToken cancellationToken) => Task.FromResult(false);
        public Task<bool> RegionExistsAsync(Guid regionId, CancellationToken cancellationToken) => Task.FromResult(false);
        public Task<Retailer?> FindRetailerAsync(Guid retailerId, CancellationToken cancellationToken) => Task.FromResult<Retailer?>(null);
        public Task<Retailer?> FindRetailerByUserIdAsync(Guid userId, CancellationToken cancellationToken) => Task.FromResult<Retailer?>(null);
        public Task<UserWarehouseAssignment?> FindWarehouseAssignmentAsync(Guid userId, Guid warehouseId, CancellationToken cancellationToken) => Task.FromResult<UserWarehouseAssignment?>(null);
        public Task<SalesGroupMember?> FindSalesGroupMembershipAsync(Guid userId, Guid salesGroupId, CancellationToken cancellationToken) => Task.FromResult<SalesGroupMember?>(null);
        public Task<IReadOnlyCollection<SalesGroupMember>> ListActiveSalesGroupMembershipsAsync(Guid userId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyCollection<SalesGroupMember>>([]);
        public Task<UserRegionAssignment?> FindRegionAssignmentAsync(Guid userId, Guid regionId, CancellationToken cancellationToken) => Task.FromResult<UserRegionAssignment?>(null);
        public Task<IReadOnlyCollection<RefreshToken>> GetActiveRefreshTokensAsync(Guid userId, DateTimeOffset now, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyCollection<RefreshToken>>(RefreshTokens.Where(token =>
                token.UserAccountId == userId && token.RevokedAt is null && token.ExpiresAt > now).ToArray());
        public Task<IReadOnlyCollection<string>> GetRolePermissionsAsync(string roleCode, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyCollection<string>>(Grants.GetValueOrDefault(roleCode) ?? []);
        public Task<bool> RoleExistsAsync(string roleCode, CancellationToken cancellationToken) =>
            Task.FromResult(true);
        public void AddUser(UserAccount user) => Users.Add(user);
        public void AddCredential(UserCredential credential) => Credentials.Add(credential);
        public void AddRefreshToken(RefreshToken refreshToken) => RefreshTokens.Add(refreshToken);
        public void AddAccountToken(AccountToken accountToken) { }
        public Task<DateTimeOffset?> FindLatestAccountTokenCreatedAtAsync(Guid userId, string purpose, CancellationToken cancellationToken) => Task.FromResult<DateTimeOffset?>(null);
        public void AddWarehouseAssignment(UserWarehouseAssignment assignment) { }
        public void AddSalesGroupMembership(SalesGroupMember membership) { }
        public void AddRegionAssignment(UserRegionAssignment assignment) { }
        public void AddAuditLog(AuditLog auditLog) { }
        public Task SaveChangesAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
