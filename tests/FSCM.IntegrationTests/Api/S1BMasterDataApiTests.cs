using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using FSCM.Application.Features.DeliveryEta;
using FSCM.Application.Features.Maps;
using FSCM.Application.Features.Retailers;
using FSCM.Application.Features.TransitTables;
using FSCM.Application.Features.WarehouseConfiguration;
using FSCM.Domain.Entities;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FSCM.IntegrationTests.Api;

public sealed class S1BMasterDataApiTests
{
    [Fact]
    public async Task Warehouse_legacy_transit_api_is_removed_and_eta_uses_shared_table()
    {
        using var identityFactory = new IdentityAuthorizationTests.IdentityApiFactory();
        var warehouseStore = new TestWarehouseStore(
            identityFactory.Admin.Id, identityFactory.WarehouseKeeper);
        var mapStore = new TestMapStore(warehouseStore);
        using var factory = identityFactory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IWarehouseConfigurationStore>();
                services.AddSingleton<IWarehouseConfigurationStore>(warehouseStore);
                services.RemoveAll<IMapStore>();
                services.AddSingleton<IMapStore>(mapStore);
                services.RemoveAll<IDeliveryEtaStore>();
                services.AddSingleton<IDeliveryEtaStore>(mapStore);
                services.RemoveAll<ITransitTableStore>();
                services.AddSingleton<ITransitTableStore>(new TestTransitTableStore());
                services.RemoveAll<TimeProvider>();
                services.AddSingleton<TimeProvider>(new FixedTimeProvider(TestMapStore.Now));
            }));
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = Bearer(identityFactory.Admin, identityFactory);

        var warehouse = await client.GetFromJsonAsync<JsonElement>(
            $"/api/v1/warehouses/{warehouseStore.Warehouse.Id}");
        Assert.Equal(120, warehouse.GetProperty("minimumStockThresholdCartons").GetInt32());
        var keeper = Assert.Single(warehouse.GetProperty("keepers").EnumerateArray());
        Assert.Equal(identityFactory.WarehouseKeeper.Id, keeper.GetProperty("userId").GetGuid());

        var warehouseGraphQlResponse = await client.PostAsJsonAsync("/graphql", new
        {
            query = "query($id: UUID!) { entities { warehouseProfile(warehouseId: $id) { id code minimumStockThresholdCartons keepers { userId fullName } } } }",
            variables = new { id = warehouseStore.Warehouse.Id }
        });
        var warehouseGraphQlBody = await warehouseGraphQlResponse.Content.ReadAsStringAsync();
        Assert.True(warehouseGraphQlResponse.IsSuccessStatusCode, warehouseGraphQlBody);
        var warehouseGraphQl = JsonDocument.Parse(warehouseGraphQlBody).RootElement;
        Assert.False(warehouseGraphQl.TryGetProperty("errors", out _), warehouseGraphQlBody);
        Assert.Equal(identityFactory.WarehouseKeeper.Id, warehouseGraphQl.GetProperty("data")
            .GetProperty("entities").GetProperty("warehouseProfile")
            .GetProperty("keepers")[0].GetProperty("userId").GetGuid());

        var legacyRoute = $"/api/v1/warehouses/{warehouseStore.Warehouse.Id}/transit-time-rules";
        Assert.Equal(System.Net.HttpStatusCode.NotFound, (await client.GetAsync(legacyRoute)).StatusCode);
        Assert.Equal(System.Net.HttpStatusCode.NotFound,
            (await client.GetAsync($"{legacyRoute}/history")).StatusCode);
        Assert.Equal(System.Net.HttpStatusCode.NotFound,
            (await client.PutAsJsonAsync(legacyRoute, new { rules = Array.Empty<object>() })).StatusCode);

        client.DefaultRequestHeaders.Authorization = Bearer(identityFactory.Sales, identityFactory);
        Assert.Equal(System.Net.HttpStatusCode.Forbidden,
            (await client.DeleteAsync($"/api/v1/mlor-configurations/{warehouseStore.Mlor.Id}")).StatusCode);
        client.DefaultRequestHeaders.Authorization = Bearer(identityFactory.Admin, identityFactory);
        Assert.Equal(System.Net.HttpStatusCode.NoContent,
            (await client.DeleteAsync($"/api/v1/mlor-configurations/{warehouseStore.Mlor.Id}")).StatusCode);
        Assert.False(warehouseStore.Mlor.IsActive);
        Assert.Equal("RetailerMlorRuleDeactivated", Assert.Single(warehouseStore.AuditLogs).Action);

        var etaResponse = await client.PostAsJsonAsync("/api/v1/eta/estimate", new
        {
            warehouseId = warehouseStore.Warehouse.Id,
            retailerId = mapStore.RetailerId,
            referenceAt = TestMapStore.Now
        });
        etaResponse.EnsureSuccessStatusCode();
        var eta = JsonDocument.Parse(await etaResponse.Content.ReadAsStringAsync()).RootElement;
        var breakdown = eta.GetProperty("breakdown");
        Assert.Equal(0, breakdown.GetProperty("waitForRunMinutes").GetInt32());
        Assert.Equal(0, breakdown.GetProperty("approvalMinutes").GetInt32());
        Assert.Equal(60, breakdown.GetProperty("waitForDispatchSlotMinutes").GetInt32());
        Assert.Equal(180_000m, eta.GetProperty("estimatedCostAmount").GetDecimal());

        var removedGraphQlResponse = await client.PostAsJsonAsync("/graphql", new
        {
            query = "query($id: UUID!) { warehouse(id: $id) { transitTimeRules { version } } transitTimeRules(warehouseId: $id) { nodes { version } } }",
            variables = new { id = warehouseStore.Warehouse.Id }
        });
        var removedGraphQl = JsonDocument.Parse(
            await removedGraphQlResponse.Content.ReadAsStringAsync()).RootElement;
        Assert.True(removedGraphQl.TryGetProperty("errors", out var errors));
        Assert.NotEmpty(errors.EnumerateArray());
    }

    [Fact]
    public async Task Admin_settings_reject_invalid_payloads_and_Sales_cannot_publish()
    {
        using var identity = new IdentityAuthorizationTests.IdentityApiFactory();
        var warehouseStore = new TestWarehouseStore(identity.Admin.Id, identity.WarehouseKeeper);
        using var factory = identity.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IWarehouseConfigurationStore>();
            services.AddSingleton<IWarehouseConfigurationStore>(warehouseStore);
            services.RemoveAll<ITransitTableStore>();
            services.AddSingleton<ITransitTableStore>(new TestTransitTableStore());
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(new FixedTimeProvider(TestMapStore.Now));
        }));
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = Bearer(identity.Admin, identity);
        foreach (var body in new object[] { new { value = "bad" }, new { value = 0 }, new { value = 1.5 }, new { } })
            Assert.Equal(System.Net.HttpStatusCode.BadRequest, (await client.PutAsJsonAsync("/api/v1/configurations/order.order_step_cartons", body)).StatusCode);
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, (await client.PutAsJsonAsync("/api/v1/configurations/batch", new
        {
            entries = new[] { new { key = "allocation.service_radius_meters", value = 33000 }, new { key = "order.order_step_cartons", value = 0 } }
        })).StatusCode);
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, (await client.PutAsJsonAsync("/api/v1/configurations/batch", new { entries = new object?[] { null } })).StatusCode);
        var invalidDate = new { maxServingDistanceMeters = 20000, effectiveFrom = TestMapStore.Now,
            bands = new[] { new { minDistanceMeters = 0, maxDistanceMeters = 20000, handlingMinutes = 60, transitMinutes = 120, estimatedCostAmount = 0 } } };
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/v1/transit-tables", invalidDate)).StatusCode);
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/v1/transit-tables", new { maxServingDistanceMeters = 20000, effectiveFrom = TestMapStore.Now.AddDays(1), bands = new object?[] { null } })).StatusCode);
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/v1/shelf-life-discounts", new { effectiveFrom = TestMapStore.Now.AddDays(1), tiers = new object?[] { null } })).StatusCode);
        client.DefaultRequestHeaders.Authorization = Bearer(identity.Sales, identity);
        Assert.Equal(System.Net.HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/api/v1/transit-tables", invalidDate)).StatusCode);
        Assert.Equal(System.Net.HttpStatusCode.Forbidden, (await client.PutAsJsonAsync("/api/v1/configurations/order.order_step_cartons", new { value = 2 })).StatusCode);
        Assert.Equal(System.Net.HttpStatusCode.Forbidden, (await client.PutAsJsonAsync("/api/v1/configurations/batch", new { entries = new[] { new { key = "order.order_step_cartons", value = 2 } } })).StatusCode);
        Assert.Equal(System.Net.HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/api/v1/promotions/campaigns", new { })).StatusCode);
    }

    [Fact]
    public async Task Admin_can_edit_retailer_profile_while_sales_declaration_authorization_is_preserved()
    {
        using var identity = new IdentityAuthorizationTests.IdentityApiFactory();
        var store = new TestRetailerStore(identity.Admin.Id, identity.Sales.Id);
        using var factory = identity.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IRetailerStore>();
            services.AddSingleton<IRetailerStore>(store);
        }));
        using var client = factory.CreateClient();
        var request = new
        {
            name = "Updated store", contactName = "Updated contact", phone = "0909888777",
            email = "updated@retailer.test", address = "Updated address", retailerType = RetailerTypes.GroceryStore,
            forecastRevenue = 40_000_000, storeSizeSquareMeters = 45, purchasingCapacity = 80,
            purchaseFrequencyPerMonth = 5, requestedCreditTermDays = 7
        };
        client.DefaultRequestHeaders.Authorization = Bearer(identity.Sales, identity);
        Assert.Equal(System.Net.HttpStatusCode.Forbidden,
            (await client.PutAsJsonAsync($"/api/v1/retailers/{store.Retailer.Id}/profile", request)).StatusCode);
        client.DefaultRequestHeaders.Authorization = Bearer(identity.Admin, identity);
        Assert.Equal(System.Net.HttpStatusCode.Forbidden,
            (await client.PutAsJsonAsync($"/api/v1/retailers/{store.Retailer.Id}/declaration", request)).StatusCode);
        var response = await client.PutAsJsonAsync($"/api/v1/retailers/{store.Retailer.Id}/profile", request);
        response.EnsureSuccessStatusCode();
        var profile = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal("Updated store", profile.GetProperty("name").GetString());
        Assert.Equal("Updated contact", profile.GetProperty("contactName").GetString());
        Assert.Equal("updated@retailer.test", store.ContactAccount.Email);
        Assert.Equal("10004127", profile.GetProperty("code").GetString());
        Assert.Equal(RetailerStatuses.Active, profile.GetProperty("status").GetString());
        Assert.Equal(14, profile.GetProperty("creditTermDays").GetInt32());
        Assert.Equal(2, profile.GetProperty("mlorDeclarations").GetArrayLength());
    }

    [Fact]
    public async Task Retailer_rest_and_graphql_return_general_information_mlor_and_sku_precedence()
    {
        using var identityFactory = new IdentityAuthorizationTests.IdentityApiFactory();
        var store = new TestRetailerStore(identityFactory.Admin.Id, identityFactory.Sales.Id);
        using var factory = identityFactory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IRetailerStore>();
                services.AddSingleton<IRetailerStore>(store);
            }));
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = Bearer(identityFactory.Admin, identityFactory);

        var detail = await client.GetFromJsonAsync<JsonElement>($"/api/v1/retailers/{store.Retailer.Id}");
        Assert.Equal("Cửa hàng An Phú", detail.GetProperty("generalInformation").GetProperty("name").GetString());
        Assert.Equal(2, detail.GetProperty("mlorDeclarations").GetArrayLength());

        var resolution = await client.GetFromJsonAsync<JsonElement>(
            $"/api/v1/retailers/{store.Retailer.Id}/mlor-resolution?productId={store.Product.Id}");
        Assert.Equal("Sku", resolution.GetProperty("sourceScope").GetString());
        Assert.Equal(0.55m, resolution.GetProperty("minimumLifeRatio").GetDecimal());

        var retailerGraphQlResponse = await client.PostAsJsonAsync("/graphql", new
        {
            query = "query($retailerId: UUID!, $productId: UUID!) { entities { retailerProfile(retailerId: $retailerId) { id declaredByName responsibleSalesName salesHistory { salesUserId salesName isActive } generalInformation { name } mlorDeclarations { scope productId minimumLifeRatio } } retailerMlorResolution(retailerId: $retailerId, productId: $productId) { sourceScope minimumLifeRatio } } }",
            variables = new { retailerId = store.Retailer.Id, productId = store.Product.Id }
        });
        var retailerGraphQlBody = await retailerGraphQlResponse.Content.ReadAsStringAsync();
        Assert.True(retailerGraphQlResponse.IsSuccessStatusCode, retailerGraphQlBody);
        var retailerGraphQl = JsonDocument.Parse(retailerGraphQlBody).RootElement;
        Assert.False(retailerGraphQl.TryGetProperty("errors", out _), retailerGraphQlBody);
        var retailerProfile = retailerGraphQl.GetProperty("data").GetProperty("entities");
        Assert.Equal("Cửa hàng An Phú", retailerProfile.GetProperty("retailerProfile")
            .GetProperty("generalInformation").GetProperty("name").GetString());
        Assert.Equal(0, retailerProfile.GetProperty("retailerProfile").GetProperty("salesHistory").GetArrayLength());
        Assert.Equal("Sku", retailerProfile.GetProperty("retailerMlorResolution")
            .GetProperty("sourceScope").GetString());

        client.DefaultRequestHeaders.Authorization = Bearer(identityFactory.Sales, identityFactory);
        Assert.Equal(System.Net.HttpStatusCode.Forbidden,
            (await client.GetAsync($"/api/v1/mlor-configurations?retailerId={store.Retailer.Id}")).StatusCode);
        var otherSales = identityFactory.AddTestUser("sales.other@test.local", FSCM.Domain.Authorization.SystemRoles.Sales);
        client.DefaultRequestHeaders.Authorization = Bearer(otherSales, identityFactory);
        Assert.Empty((await client.GetFromJsonAsync<JsonElement>("/api/v1/retailers?scope=mine"))
            .GetProperty("items").EnumerateArray());
        Assert.Equal(System.Net.HttpStatusCode.NotFound,
            (await client.GetAsync($"/api/v1/retailers/{store.Retailer.Id}")).StatusCode);

        store.Retailer.Status = RetailerStatuses.PendingApproval;
        client.DefaultRequestHeaders.Authorization = Bearer(identityFactory.Admin, identityFactory);
        var review = await client.PostAsJsonAsync($"/api/v1/retailers/{store.Retailer.Id}/review", new
        {
            approve = true,
            creditTermDays = 14,
            creditLimit = 25_000_000m,
            reason = "Hồ sơ và MLOR hợp lệ"
        });
        review.EnsureSuccessStatusCode();
        var reviewed = JsonDocument.Parse(await review.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(RetailerStatuses.Active, reviewed.GetProperty("status").GetString());
        Assert.Equal("10005000", reviewed.GetProperty("code").GetString());

    }

    [Fact]
    public async Task Mobile_order_screen_reads_only_order_step_configuration()
    {
        using var identity = new IdentityAuthorizationTests.IdentityApiFactory();
        var warehouseStore = new TestWarehouseStore(identity.Admin.Id, identity.WarehouseKeeper);
        foreach (var (key, value) in new[] { ("order.order_step_cartons", "5"), ("mlor.default_ratio", "0.3") })
            warehouseStore.Current.Add(new SystemConfiguration
            {
                Id = Guid.NewGuid(), ConfigKey = key, ConfigValue = value, ValueType = "number", Version = 1,
                IsActive = true, EffectiveFrom = TestMapStore.Now, CreatedAt = TestMapStore.Now, UpdatedAt = TestMapStore.Now
            });
        using var factory = identity.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IWarehouseConfigurationStore>();
            services.AddSingleton<IWarehouseConfigurationStore>(warehouseStore);
        }));
        var retailer = identity.AddTestUser("rt-order-step@test.local", FSCM.Domain.Authorization.SystemRoles.Retailer);
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = Bearer(retailer, identity);

        identity.SetPermissions(FSCM.Domain.Authorization.SystemRoles.Retailer, "mobile-rt-orders");
        Assert.Equal(System.Net.HttpStatusCode.Forbidden, (await client.GetAsync("/api/v1/configurations")).StatusCode);

        identity.SetPermissions(FSCM.Domain.Authorization.SystemRoles.Retailer,
            "mobile-rt-order-create", "api:BusinessConfigurations.List");
        var rows = await client.GetFromJsonAsync<JsonElement>("/api/v1/configurations");
        string[] retailerKeys = ["complaint.max_evidence_images", "order.order_step_cartons"];
        Assert.Equal(retailerKeys, rows.EnumerateArray().Select(row => row.GetProperty("key").GetString()).Order());

        var graphResponse = await client.PostAsJsonAsync("/graphql", new
        {
            query = "query { businessConfigurations { key value version } }"
        });
        var graphBody = await graphResponse.Content.ReadAsStringAsync();
        var graph = JsonDocument.Parse(graphBody).RootElement;
        Assert.False(graph.TryGetProperty("errors", out _), graphBody);
        Assert.Equal(retailerKeys, graph.GetProperty("data").GetProperty("businessConfigurations")
            .EnumerateArray().Select(row => row.GetProperty("key").GetString()).Order());

        client.DefaultRequestHeaders.Authorization = Bearer(identity.Admin, identity);
        var adminRows = await client.GetFromJsonAsync<JsonElement>("/api/v1/configurations");
        var adminKeys = adminRows.EnumerateArray().Select(row => row.GetProperty("key").GetString()).ToArray();
        Assert.All(warehouseStore.Current, row => Assert.Contains(row.ConfigKey, adminKeys));
        Assert.Contains(BusinessConfigurationKeys.ProductionHolidays, adminKeys);
        var quoteWindow = Assert.Single(adminRows.EnumerateArray(),
            row => row.GetProperty("key").GetString() == BusinessConfigurationKeys.QuoteResponseWindowMinutes);
        Assert.Equal(BusinessConfigurationKeys.DefaultQuoteResponseWindowMinutes, quoteWindow.GetProperty("value").GetInt32());
        var adminGraphResponse = await client.PostAsJsonAsync("/graphql", new
        {
            query = "query { businessConfigurations { key value version } }"
        });
        var adminGraphBody = await adminGraphResponse.Content.ReadAsStringAsync();
        var adminGraph = JsonDocument.Parse(adminGraphBody).RootElement;
        Assert.False(adminGraph.TryGetProperty("errors", out _), adminGraphBody);
        var adminGraphKeys = adminGraph.GetProperty("data").GetProperty("businessConfigurations").EnumerateArray()
            .Select(row => row.GetProperty("key").GetString());
        Assert.Equal(adminKeys.Order(), adminGraphKeys.Order());
        var securityPolicy = Assert.Single(adminGraph.GetProperty("data").GetProperty("businessConfigurations").EnumerateArray(),
            row => row.GetProperty("key").GetString() == FSCM.Application.Features.Identity.PasswordSecurityPolicy.Key);
        Assert.Equal(5, securityPolicy.GetProperty("value").GetProperty("maxFailedAttempts").GetInt32());
        client.DefaultRequestHeaders.Authorization = Bearer(retailer, identity);
        var forbidden = await client.PutAsJsonAsync("/api/v1/configurations/auth.password_security", new
        {
            value = new { maxFailedAttempts = 2, lockoutMinutes = 7, notifyFailedPassword = false, notifyAccountLocked = true }
        });
        Assert.Equal(System.Net.HttpStatusCode.Forbidden, forbidden.StatusCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Brevo_security_email_uses_correct_template_escaped_values_and_Vietnam_time(bool locked)
    {
        using var identity = new IdentityAuthorizationTests.IdentityApiFactory();
        var store = new TestWarehouseStore(identity.Admin.Id, identity.WarehouseKeeper);
        var handler = new SecurityEmailHandler();
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://email.test/v3/") };
        var sender = new FSCM.Infrastructure.ExternalServices.BrevoTransactionalEmailSender(http,
            Microsoft.Extensions.Options.Options.Create(new FSCM.Infrastructure.ExternalServices.BrevoOptions
                { ApiKey = "test-only", SenderEmail = "sender@test.invalid" }), store);
        var now = new DateTimeOffset(2026, 12, 2, 3, 0, 0, TimeSpan.Zero);
        await sender.SendPasswordSecurityAsync(new("recipient@test.invalid", "<An>", locked ? 3 : 1,
            3, 7, now, locked ? now.AddMinutes(7) : null), default);
        using var document = JsonDocument.Parse(handler.Body!);
        var email = document.RootElement;
        Assert.Equal("recipient@test.invalid", email.GetProperty("to")[0].GetProperty("email").GetString());
        var subject = email.GetProperty("subject").GetString()!;
        Assert.Contains(locked ? "bị khóa" : "nhập sai", subject);
        var body = email.GetProperty("htmlContent").GetString()!;
        Assert.Contains("&lt;An&gt;", body);
        Assert.Contains("02/12/2026 10:00:00 UTC+07:00", body);
        if (locked) Assert.Contains("02/12/2026 10:07:00 UTC+07:00", body);
        else Assert.Contains("1/3", body);
        Assert.DoesNotContain("{{", body);
        Assert.DoesNotContain("Quy tắc OTP", body);
    }

    private sealed class SecurityEmailHandler : HttpMessageHandler
    {
        public string? Body { get; private set; }
        public int Count { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal("/v3/smtp/email", request.RequestUri!.AbsolutePath);
            Body = await request.Content!.ReadAsStringAsync(ct);
            Count++;
            return new(System.Net.HttpStatusCode.Created);
        }
    }

    [Fact]
    public async Task Password_login_uses_saved_policy_and_sends_only_one_lock_notification()
    {
        using var identity = new IdentityAuthorizationTests.IdentityApiFactory();
        identity.SetPassword(identity.WarehouseKeeper, IdentityAuthorizationTests.IdentityApiFactory.LocalPassword);
        var store = new TestWarehouseStore(identity.Admin.Id, identity.WarehouseKeeper);
        store.Current.Add(new SystemConfiguration { ConfigKey = FSCM.Application.Features.Identity.PasswordSecurityPolicy.Key,
            ConfigValue = """{"maxFailedAttempts":2,"lockoutMinutes":7,"notifyFailedPassword":true,"notifyAccountLocked":true}""", IsActive = true });
        var handler = new SecurityEmailHandler();
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://email.test/v3/") };
        var sender = new FSCM.Infrastructure.ExternalServices.BrevoTransactionalEmailSender(http,
            Microsoft.Extensions.Options.Options.Create(new FSCM.Infrastructure.ExternalServices.BrevoOptions
                { ApiKey = "test-only", SenderEmail = "sender@test.invalid" }), store);
        using var factory = identity.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IWarehouseConfigurationStore>();
            services.AddSingleton<IWarehouseConfigurationStore>(store);
            services.RemoveAll<FSCM.Application.Features.Identity.ITransactionalEmailSender>();
            services.AddSingleton<FSCM.Application.Features.Identity.ITransactionalEmailSender>(sender);
        }));
        using var client = factory.CreateClient();
        for (var i = 0; i < 2; i++)
        {
            using var failure = await client.PostAsJsonAsync("/api/v1/auth/login", new
                { identifier = identity.WarehouseKeeper.Email, password = "Wrong#Pass123" });
            Assert.Equal(System.Net.HttpStatusCode.Unauthorized, failure.StatusCode);
        }
        Assert.Equal(2, handler.Count);
        using var lastEmail = JsonDocument.Parse(handler.Body!);
        Assert.Contains("7 ph", lastEmail.RootElement.GetProperty("htmlContent").GetString());
        using var locked = await client.PostAsJsonAsync("/api/v1/auth/login", new
            { identifier = identity.WarehouseKeeper.Email, password = IdentityAuthorizationTests.IdentityApiFactory.LocalPassword });
        Assert.Equal(System.Net.HttpStatusCode.Locked, locked.StatusCode);
        Assert.Equal(2, handler.Count);
    }

    private static AuthenticationHeaderValue Bearer(
        UserAccount user, IdentityAuthorizationTests.IdentityApiFactory factory) =>
        new("Bearer", factory.CreateToken(user));

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    internal sealed class TestWarehouseStore : IWarehouseConfigurationStore
    {
        public TestWarehouseStore(Guid adminId, UserAccount warehouseKeeper)
        {
            AdminId = adminId;
            Warehouse = new Warehouse
            {
                Id = Guid.NewGuid(),
                Code = "WH-TD",
                Name = "Kho Thủ Đức",
                RegionId = Guid.NewGuid(),
                Address = "Thành phố Thủ Đức",
                MinimumStockThresholdCartons = 120,
                IsActive = true,
                CreatedAt = TestMapStore.Now,
                UpdatedAt = TestMapStore.Now
            };
            Location = new MapLocation
            {
                Id = Guid.NewGuid(),
                WarehouseId = Warehouse.Id,
                Latitude = 10.8m,
                Longitude = 106.7m,
                Provider = "Manual",
                Version = 1,
                CreatedAt = TestMapStore.Now,
                UpdatedAt = TestMapStore.Now
            };
            Rules.Add(new TransitTimeRule
            {
                Id = Guid.NewGuid(),
                WarehouseId = Warehouse.Id,
                MinDistanceMeters = 0,
                MaxDistanceMeters = 20_000,
                HandlingMinutes = 60,
                TransitMinutes = 120,
                EstimatedTransportCost = 180_000m,
                MaxServingDistanceMeters = 20_000,
                Version = 1,
                EffectiveFrom = TestMapStore.Now,
                IsActive = true,
                CreatedAt = TestMapStore.Now,
                UpdatedAt = TestMapStore.Now
            });
            Keeper = new WarehouseKeeperView(
                Warehouse.Id, warehouseKeeper.Id, warehouseKeeper.FullName, warehouseKeeper.Email);
            Mlor = new RetailerProductMlor
            {
                Id = Guid.NewGuid(),
                RetailerId = Guid.NewGuid(),
                ProductId = Guid.NewGuid(),
                MinimumLifeRatio = 0.3m,
                Version = 1,
                UpdatedByUserId = adminId,
                EffectiveFrom = TestMapStore.Now,
                IsActive = true
            };
        }

        public Guid AdminId { get; }
        public Warehouse Warehouse { get; }
        public MapLocation Location { get; }
        public List<TransitTimeRule> Rules { get; } = [];
        public WarehouseKeeperView Keeper { get; }
        public RetailerProductMlor Mlor { get; }
        public List<AuditLog> AuditLogs { get; } = [];
        public Task<IReadOnlyCollection<WarehouseView>> ListWarehousesAsync(bool includeInactive, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyCollection<WarehouseView>>([new(Warehouse, Location)]);
        public Task<WarehouseView?> FindWarehouseViewAsync(Guid warehouseId, CancellationToken cancellationToken) => Task.FromResult<WarehouseView?>(warehouseId == Warehouse.Id ? new(Warehouse, Location) : null);
        public Task<Region?> FindRegionAsync(Guid regionId, CancellationToken cancellationToken) =>
            Task.FromResult<Region?>(new Region { Id = regionId, IsActive = true });
        public Task<Warehouse?> FindWarehouseAsync(Guid warehouseId, CancellationToken cancellationToken) => Task.FromResult<Warehouse?>(warehouseId == Warehouse.Id ? Warehouse : null);
        public Task<Warehouse?> FindWarehouseByCodeAsync(string code, CancellationToken cancellationToken) => Task.FromResult<Warehouse?>(code == Warehouse.Code ? Warehouse : null);
        public Task<MapLocation?> FindWarehouseLocationAsync(Guid warehouseId, CancellationToken cancellationToken) => Task.FromResult<MapLocation?>(warehouseId == Warehouse.Id ? Location : null);
        public Task<IReadOnlyCollection<WarehouseKeeperView>> ListActiveWarehouseKeepersAsync(
            IReadOnlyCollection<Guid> warehouseIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyCollection<WarehouseKeeperView>>(
                warehouseIds.Contains(Warehouse.Id) ? [Keeper] : []);
        public void AddWarehouse(Warehouse warehouse) { }
        public void AddLocation(MapLocation location) { }
        public Task<IReadOnlyCollection<TransitTimeRule>> ListTransitRulesAsync(Guid warehouseId, bool includeInactive, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyCollection<TransitTimeRule>>(Rules.Where(item => includeInactive || item.IsActive).ToArray());
        public Task<IReadOnlyCollection<TransitTimeRule>> ListTransitRulesAsync(IReadOnlyCollection<Guid> warehouseIds, bool includeInactive, CancellationToken cancellationToken) => ListTransitRulesAsync(Warehouse.Id, includeInactive, cancellationToken);
        public void AddTransitRules(IEnumerable<TransitTimeRule> rules) => Rules.AddRange(rules);
        public Task<IReadOnlyCollection<MlorView>> ListMlorAsync(Guid? retailerId, Guid? productCategoryId, Guid? productId, bool includeInactive, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyCollection<MlorView>>([]);
        public Task<RetailerProductMlor?> FindActiveMlorAsync(Guid retailerId, Guid? productCategoryId, Guid? productId, CancellationToken cancellationToken) => Task.FromResult<RetailerProductMlor?>(null);
        public Task<RetailerProductMlor?> FindMlorAsync(Guid mlorId, CancellationToken cancellationToken) =>
            Task.FromResult<RetailerProductMlor?>(mlorId == Mlor.Id ? Mlor : null);
        public Task<Retailer?> FindRetailerAsync(Guid retailerId, CancellationToken cancellationToken) => Task.FromResult<Retailer?>(null);
        public Task<Product?> FindProductAsync(Guid productId, CancellationToken cancellationToken) => Task.FromResult<Product?>(null);
        public Task<ProductCategory?> FindCategoryAsync(Guid categoryId, CancellationToken cancellationToken) => Task.FromResult<ProductCategory?>(null);
        public void AddMlor(RetailerProductMlor mlor) { }
        public void AddAuditLog(AuditLog auditLog) => AuditLogs.Add(auditLog);
        public List<SystemConfiguration> Current { get; } = [];
        public Task<IReadOnlyCollection<SystemConfiguration>> ListCurrentConfigurationsAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyCollection<SystemConfiguration>>(Current.ToArray());
        public Task<IReadOnlyCollection<SystemConfiguration>> ListConfigurationHistoryAsync(string key, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyCollection<SystemConfiguration>>([]);
        public Task<SystemConfiguration?> FindCurrentConfigurationAsync(string key, CancellationToken cancellationToken) =>
            Task.FromResult(Current.SingleOrDefault(row => row.ConfigKey == key && row.IsActive));
        public void AddConfiguration(SystemConfiguration configuration) { }
        public Task SaveChangesAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class TestMapStore(TestWarehouseStore warehouseStore) : IMapStore, IDeliveryEtaStore
    {
        public static readonly DateTimeOffset Now = new(2026, 10, 22, 1, 0, 0, TimeSpan.Zero);
        public Guid RetailerId { get; } = Guid.NewGuid();
        private MapLocation RetailerLocation => new()
        {
            Id = Guid.Parse("c0000000-0000-0000-0000-000000000002"),
            RetailerId = RetailerId,
            Latitude = 10.7m,
            Longitude = 106.8m,
            Provider = "Manual",
            Version = 1,
            CreatedAt = Now,
            UpdatedAt = Now
        };
        public Task<bool> WarehouseExistsAsync(Guid warehouseId, CancellationToken cancellationToken) => Task.FromResult(warehouseId == warehouseStore.Warehouse.Id);
        public Task<bool> RetailerExistsAsync(Guid retailerId, CancellationToken cancellationToken) => Task.FromResult(retailerId == RetailerId);
        public Task<MapLocation?> FindLocationAsync(string entityType, Guid entityId, bool tracking, CancellationToken cancellationToken) => Task.FromResult<MapLocation?>(entityType == "warehouse" ? warehouseStore.Location : RetailerLocation);
        public Task<MapDistanceCache?> FindActiveDistanceAsync(Guid warehouseId, Guid retailerId, bool tracking, CancellationToken cancellationToken) => Task.FromResult<MapDistanceCache?>(new()
        {
            Id = Guid.NewGuid(),
            WarehouseId = warehouseId,
            RetailerId = retailerId,
            OriginLocationId = warehouseStore.Location.Id,
            DestinationLocationId = RetailerLocation.Id,
            OriginLocationVersion = 1,
            DestinationLocationVersion = 1,
            DistanceMeters = 12_000,
            DurationSeconds = 1_800,
            Provider = "VietMap",
            ProviderStatus = "ROUTE_EXISTS",
            Version = 2,
            CalculatedAt = Now.AddHours(-1),
            ExpiresAt = Now.AddHours(23),
            IsActive = true
        });
        public Task<IReadOnlyCollection<MapDistanceCache>> ListDistancesAsync(Guid? warehouseId, Guid? retailerId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyCollection<MapDistanceCache>>([]);
        public Task<SystemConfiguration?> FindScheduleConfigurationAsync(CancellationToken cancellationToken) =>
            Task.FromResult<SystemConfiguration?>(new()
            {
                ConfigKey = "eta.schedule",
                ConfigValue = "{\"timeZone\":\"Asia/Ho_Chi_Minh\",\"preparationMinutes\":240," +
                    "\"bufferMinutes\":60,\"dispatchSlotsLocalTime\":[\"06:00\",\"14:00\"]}",
                Version = 3,
                IsActive = true
            });
        public Task<MapDistanceCache?> FindDistanceAsync(Guid warehouseId, Guid retailerId, CancellationToken cancellationToken) =>
            FindActiveDistanceAsync(warehouseId, retailerId, false, cancellationToken);
        public Task<MapLocation?> FindLocationAsync(string entityType, Guid entityId, CancellationToken cancellationToken) =>
            FindLocationAsync(entityType, entityId, false, cancellationToken);
        public void AddLocation(MapLocation location) { }
        public void AddDistance(MapDistanceCache distance) { }
        public Task SaveChangesAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class TestTransitTableStore : ITransitTableStore
    {
        private readonly TransitTable _table = new()
        {
            Id = Guid.NewGuid(),
            Version = 1,
            MaxServingDistanceMeters = 20_000,
            EffectiveFrom = TestMapStore.Now.AddDays(-1),
            IsActive = true
        };

        private TransitTableView View => new(_table,
        [
            new TransitTableBand
            {
                TransitTableId = _table.Id,
                MinDistanceMeters = 0,
                MaxDistanceMeters = 20_000,
                HandlingMinutes = 60,
                TransitMinutes = 120,
                EstimatedCostAmount = 180_000m
            }
        ]);

        public Task<TransitTableView?> FindCurrentAsync(CancellationToken cancellationToken) => Task.FromResult<TransitTableView?>(View);
        public Task<TransitTableView?> FindByVersionAsync(int version, CancellationToken cancellationToken) => Task.FromResult<TransitTableView?>(version == 1 ? View : null);
        public Task<TransitTableView?> FindEffectiveAtAsync(DateTimeOffset at, CancellationToken cancellationToken) => Task.FromResult<TransitTableView?>(View);
        public Task<IReadOnlyCollection<TransitTableView>> ListAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyCollection<TransitTableView>>([View]);
        public Task<TransitTable?> FindCurrentForUpdateAsync(CancellationToken cancellationToken) => Task.FromResult<TransitTable?>(_table);
        public Task<int> MaxVersionAsync(CancellationToken cancellationToken) => Task.FromResult(1);
        public void AddTable(TransitTable table) { }
        public void AddBands(IEnumerable<TransitTableBand> bands) { }
        public void AddAuditLog(AuditLog auditLog) { }
        public Task SaveChangesAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class TestRetailerStore : IRetailerStore
    {
        public TestRetailerStore(Guid adminId, Guid salesId)
        {
            SalesId = salesId;
            Retailer = new Retailer
            {
                Id = Guid.NewGuid(),
                UserAccountId = ContactAccount.Id,
                RegionId = Guid.NewGuid(),
                Code = "10004127",
                Name = "Cửa hàng An Phú",
                Address = "Thành phố Hồ Chí Minh",
                Status = RetailerStatuses.Active,
                RetailerType = RetailerTypes.GroceryStore,
                StoreSizeSquareMeters = 40,
                PurchaseFrequencyPerMonth = 4,
                CreditTermDays = 14,
                DeclaredByUserId = salesId,
                CreatedAt = TestMapStore.Now,
                UpdatedAt = TestMapStore.Now
            };
            Category = new ProductCategory { Id = Guid.NewGuid(), Code = "CAT-02", Name = "Sữa", IsActive = true };
            Product = new Product { Id = Guid.NewGuid(), ProductCategoryId = Category.Id, Sku = "SKU001", Name = "Sữa tươi", Status = "Published", ShelfLifeHours = 168 };
            Mlors.Add(new RetailerProductMlor { Id = Guid.NewGuid(), RetailerId = Retailer.Id, ProductCategoryId = Category.Id, MinimumLifeRatio = 0.3m, Version = 1, UpdatedByUserId = salesId, EffectiveFrom = TestMapStore.Now, IsActive = true });
            Mlors.Add(new RetailerProductMlor { Id = Guid.NewGuid(), RetailerId = Retailer.Id, ProductId = Product.Id, MinimumLifeRatio = 0.55m, Version = 2, UpdatedByUserId = adminId, EffectiveFrom = TestMapStore.Now, IsActive = true });
        }

        public Retailer Retailer { get; }
        public UserAccount ContactAccount { get; } = new()
        {
            Id = Guid.NewGuid(), Email = "retailer@fscm.local", Phone = "0909000000",
            FullName = "Nguyễn Văn Minh", Role = FSCM.Domain.Authorization.SystemRoles.Retailer
        };
        public Guid SalesId { get; }
        public ProductCategory Category { get; }
        public Product Product { get; }
        public List<RetailerProductMlor> Mlors { get; } = [];
        public Task<IReadOnlyCollection<RetailerView>> ListAsync(Guid actorUserId, string actorRole, string? status, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyCollection<RetailerView>>(
                actorRole == FSCM.Domain.Authorization.SystemRoles.Sales && actorUserId != SalesId
                    ? []
                    : [new(Retailer, ContactAccount.FullName, ContactAccount.Phone!, ContactAccount.Email, Guid.NewGuid(), "HCM-A", null)]);
        public Task<RetailerView?> FindViewAsync(Guid retailerId, CancellationToken cancellationToken) => Task.FromResult<RetailerView?>(new(Retailer, ContactAccount.FullName, ContactAccount.Phone!, ContactAccount.Email, Guid.NewGuid(), "HCM-A", null));
        public Task<RetailerSalesAssignment?> FindActiveAssignmentForUpdateAsync(Guid retailerId, CancellationToken cancellationToken) => Task.FromResult<RetailerSalesAssignment?>(null);
        public Task<Retailer?> FindForUpdateAsync(Guid retailerId, CancellationToken cancellationToken) => Task.FromResult<Retailer?>(Retailer);
        public Task<UserAccount?> FindContactAccountForUpdateAsync(Guid accountId, CancellationToken cancellationToken) =>
            Task.FromResult<UserAccount?>(accountId == ContactAccount.Id ? ContactAccount : null);
        public Task<RetailerDeclarationContact?> FindDeclarationContactForUpdateAsync(Guid retailerId, CancellationToken cancellationToken) => Task.FromResult<RetailerDeclarationContact?>(null);
        public Task<IReadOnlyList<UserAccount>> FindUnassignedRetailerAccountsAsync(
            string email, string phone, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<UserAccount>>([]);
        public Task<Retailer?> FindDuplicateAsync(
            string name, string? phone, string? email, string? address,
            Guid? excludedRetailerId, CancellationToken cancellationToken) => Task.FromResult<Retailer?>(null);
        public Task<bool> ContactAccountExistsAsync(
            string phone, string email, Guid? excludedRetailerId, CancellationToken cancellationToken) => Task.FromResult(false);
        public Task<IReadOnlyCollection<RetailerMlorView>> ListMlorDeclarationsAsync(IReadOnlyCollection<Guid> retailerIds, bool includeInactive, bool tracking, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyCollection<RetailerMlorView>>(Mlors.Where(item => includeInactive || item.IsActive).Select(item => new RetailerMlorView(item, item.ProductCategoryId.HasValue ? Category.Code : null, item.ProductCategoryId.HasValue ? Category.Name : null, item.ProductId.HasValue ? Product.Sku : null, item.ProductId.HasValue ? Product.Name : null)).ToArray());
        public Task<ProductCategory?> FindCategoryAsync(Guid categoryId, CancellationToken cancellationToken) => Task.FromResult<ProductCategory?>(Category);
        public Task<Product?> FindProductAsync(Guid productId, CancellationToken cancellationToken) => Task.FromResult<Product?>(Product);
        public Task<IReadOnlyCollection<ProductCategory>> ListCategoriesAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyCollection<ProductCategory>>([Category]);
        public Task<SystemConfiguration?> FindCurrentConfigurationAsync(string key, CancellationToken cancellationToken) => Task.FromResult<SystemConfiguration?>(null);
        public Task<MapLocation?> FindLocationForUpdateAsync(Guid retailerId, CancellationToken cancellationToken) => Task.FromResult<MapLocation?>(null);
        public Task<bool> CanDeclareForGroupAsync(Guid userId, Guid regionId, Guid salesGroupId, CancellationToken cancellationToken) => Task.FromResult(true);
        public Task<bool> IsActiveSalesGroupInRegionAsync(Guid regionId, Guid salesGroupId, CancellationToken cancellationToken) => Task.FromResult(true);
        public Task<RetailerTerritoryAccess?> FindTerritoryAccessAsync(Guid userId, Guid retailerId, CancellationToken cancellationToken) => Task.FromResult<RetailerTerritoryAccess?>(null);
        public Task<bool> IsActiveSalesUserAsync(Guid userId, CancellationToken cancellationToken) => Task.FromResult(true);
        public Task<string> NextDeclarationCodeAsync(CancellationToken cancellationToken) => Task.FromResult("KB-0100");
        public Task<string> NextBusinessCodeAsync(CancellationToken cancellationToken) => Task.FromResult("10005000");
        public void Add(Retailer retailer) { }
        public void AddContactAccount(UserAccount userAccount) { }
        public void AddDeclarationContact(RetailerDeclarationContact contact) { }
        public void RemoveDeclarationContact(RetailerDeclarationContact contact) { }
        public void AddAssignment(RetailerSalesAssignment assignment) { }
        public void AddLocation(MapLocation location) { }
        public void AddMlor(RetailerProductMlor mlor) => Mlors.Add(mlor);
        public void AddAuditLog(AuditLog auditLog) { }
        public Task SaveChangesAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
