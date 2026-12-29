using FSCM.Application.Features.WarehouseConfiguration;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.WarehouseConfiguration;

public sealed class WarehouseConfigurationServiceTests
{
    [Fact]
    public async Task Production_holidays_are_sorted_versioned_and_can_be_cleared()
    {
        var f = new Fixture();
        const string key = BusinessConfigurationKeys.ProductionHolidays;
        var initial = Assert.Single(await f.Service.ListCurrentConfigurationsAsync(default), c => c.Key == key);
        Assert.Equal("[]", initial.Value.GetRawText());
        var admin = Guid.NewGuid();
        var saved = await f.Service.UpdateConfigurationAsync(key, """["2028-02-29","2028-01-01"]""", admin, default);
        Assert.Equal("""["2028-01-01","2028-02-29"]""", saved.Value.GetRawText());
        foreach (var invalid in new[] { "null", "{}", "[null]", """["2027-02-29"]""", """["2028-01-01","2028-01-01"]""" })
            await Assert.ThrowsAsync<WarehouseConfigurationOperationException>(() =>
                f.Service.UpdateConfigurationAsync(key, invalid, admin, default));
        var cleared = await f.Service.UpdateConfigurationAsync(key, "[]", admin, default);
        Assert.Equal(2, cleared.Version);
        Assert.Equal("[]", cleared.Value.GetRawText());
    }

    [Fact]
    public async Task Return_discrepancy_reasons_are_configured_separately_from_factory_receiving()
    {
        var f = new Fixture();
        var settings = new ReceivingReasonSettings(f.Store);
        var admin = Guid.NewGuid();
        string[] factoryDefaults = ["Nhà máy giao thiếu", "Nhà máy giao dư", "Thùng hỏng cách ly"];
        Assert.Equal(["Nhà bán lẻ chưa bàn giao đủ", "Thiếu trong quá trình thu hồi/vận chuyển"],
            (await settings.ReturnOptionsAsync(default)).DiscrepancyReasons.Select(row => row.Label));

        await f.Service.UpdateConfigurationAsync("receiving.return_discrepancy_reasons",
            """[{"label":"Khách trả thiếu","enabled":true},{"label":"Lý do đã tắt","enabled":false}]""", admin, default);

        Assert.Equal("Khách trả thiếu", Assert.Single((await settings.ReturnOptionsAsync(default)).DiscrepancyReasons).Label);
        Assert.Equal(factoryDefaults, (await settings.OptionsAsync(default)).DiscrepancyReasons.Select(row => row.Label));
        Assert.Equal(2, (await settings.SettingsAsync(default)).ReturnDiscrepancyReasons.Count);

        await f.Service.UpdateConfigurationAsync(ReceivingReasonSettings.DiscrepancyReasonKey, """["Xe nhà máy giao thiếu"]""", admin, default);
        Assert.Equal("Khách trả thiếu", Assert.Single((await settings.ReturnOptionsAsync(default)).DiscrepancyReasons).Label);
        await Assert.ThrowsAsync<WarehouseConfigurationOperationException>(() => f.Service.UpdateConfigurationAsync(
            ReceivingReasonSettings.ReturnDiscrepancyReasonKey, """["Trùng","Trùng"]""", admin, default));
    }

    [Fact]
    public async Task Allocation_cutoffs_have_server_defaults_and_live_versioned_updates()
    {
        var f = new Fixture();
        var defaults = Assert.Single(await f.Service.ListCurrentConfigurationsAsync(default), c => c.Key == "allocation.cutoff_times");
        Assert.Equal("[\"09:00\",\"13:00\",\"17:00\"]", defaults.Value.GetRawText());
        Assert.Empty(f.Store.Configurations);
        await f.Service.UpdateConfigurationAsync("allocation.cutoff_times", "[\"08:30\",\"12:15\",\"18:45\"]", Guid.NewGuid(), default);
        await f.Service.UpdateConfigurationAsync("allocation.cutoff_times", "[\"08:00\",\"12:00\",\"18:00\"]", Guid.NewGuid(), default);
        var current = Assert.Single(await f.Service.ListCurrentConfigurationsAsync(default), c => c.Key == "allocation.cutoff_times");
        Assert.Equal(2, current.Version);
        Assert.Equal("08:00", current.Value[0].GetString());
        Assert.Equal(2, f.Store.Configurations.Count);
        Assert.Single(f.Store.Configurations, c => c.IsActive);
    }

    [Theory]
    [InlineData("[\"10:00\"]")]
    [InlineData("[\"09:00\",\"11:00\",\"13:00\",\"17:00\",\"20:00\"]")]
    public async Task Any_number_of_ordered_allocation_cutoffs_is_accepted(string json)
    {
        var f = new Fixture();
        await f.Service.UpdateConfigurationAsync("allocation.cutoff_times", json, Guid.NewGuid(), default);
        Assert.Single(f.Store.Configurations);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("[\"09:00\",\"13:00\",\"17:00\",\"16:00\"]")]
    [InlineData("[\"00:00\",\"00:01\",\"00:02\",\"00:03\",\"00:04\",\"00:05\",\"00:06\",\"00:07\",\"00:08\",\"00:09\",\"00:10\",\"00:11\",\"00:12\",\"00:13\",\"00:14\",\"00:15\",\"00:16\",\"00:17\",\"00:18\",\"00:19\",\"00:20\",\"00:21\",\"00:22\",\"00:23\",\"00:24\"]")]
    [InlineData("[\"09:00\",\"09:00\",\"17:00\"]")]
    [InlineData("[\"13:00\",\"09:00\",\"17:00\"]")]
    [InlineData("[\"9:00\",\"13:00\",\"17:00\"]")]
    [InlineData("[\"09:00\",\"13:00\",\"24:00\"]")]
    [InlineData("[\"09:00:00\",\"13:00\",\"17:00\"]")]
    [InlineData("[9,13,17]")]
    public async Task Invalid_allocation_cutoffs_do_not_write_any_configuration(string json)
    {
        var f = new Fixture();
        await Assert.ThrowsAsync<WarehouseConfigurationOperationException>(() => f.Service.UpdateConfigurationsAsync([
            new(BusinessConfigurationKeys.OrderStepCartons, "2"), new("allocation.cutoff_times", json)
        ], Guid.NewGuid(), default));
        Assert.Empty(f.Store.Configurations);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("2.5")]
    public async Task Complaint_image_limit_must_be_a_positive_whole_number(string json)
    {
        var f = new Fixture();
        await Assert.ThrowsAsync<WarehouseConfigurationOperationException>(() => f.Service.UpdateConfigurationsAsync(
            [new(BusinessConfigurationKeys.ComplaintMaxEvidenceImages, json)], Guid.NewGuid(), default));
        Assert.Empty(f.Store.Configurations);
    }

    [Theory]
    [InlineData(0, 15)]
    [InlineData(21, 15)]
    [InlineData(5, 0)]
    [InlineData(5, 1441)]
    public async Task Invalid_password_security_policy_is_rejected_without_writes(int attempts, int minutes)
    {
        var f = new Fixture();
        var json = System.Text.Json.JsonSerializer.Serialize(new { maxFailedAttempts = attempts,
            lockoutMinutes = minutes, notifyFailedPassword = true, notifyAccountLocked = true });
        await Assert.ThrowsAsync<WarehouseConfigurationOperationException>(() => f.Service.UpdateConfigurationAsync(
            FSCM.Application.Features.Identity.PasswordSecurityPolicy.Key, json, Guid.NewGuid(), default));
        Assert.Empty(f.Store.Configurations);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"maxFailedAttempts\":\"5\",\"lockoutMinutes\":15,\"notifyFailedPassword\":true,\"notifyAccountLocked\":true}")]
    [InlineData("{\"maxFailedAttempts\":5,\"lockoutMinutes\":15,\"notifyFailedPassword\":\"true\",\"notifyAccountLocked\":true}")]
    [InlineData("{\"maxFailedAttempts\":5,\"lockoutMinutes\":15,\"notifyFailedPassword\":true,\"notifyAccountLocked\":true,\"extra\":1}")]
    public async Task Password_security_rejects_incomplete_or_incorrect_types(string json)
    {
        var f = new Fixture();
        await Assert.ThrowsAsync<WarehouseConfigurationOperationException>(() => f.Service.UpdateConfigurationAsync(
            FSCM.Application.Features.Identity.PasswordSecurityPolicy.Key, json, Guid.NewGuid(), default));
        Assert.Empty(f.Store.Configurations);
    }

    [Theory]
    [InlineData(EmailTemplates.FailedPasswordKey, "failedAttempts")]
    [InlineData(EmailTemplates.AccountLockedKey, "lockedUntil")]
    public async Task Security_email_templates_are_configurable_encoded_and_do_not_include_otp_footer(string key, string required)
    {
        var f = new Fixture();
        var json = System.Text.Json.JsonSerializer.Serialize(new { subject = "Cảnh báo {{recipientName}}", body = "{{recipientName}} {{" + required + "}}" });
        await f.Service.UpdateConfigurationAsync(key, json, Guid.NewGuid(), default);
        var rendered = await EmailTemplates.RenderAsync(f.Store, key, new Dictionary<string, string>
            { ["recipientName"] = "<script>{{otp}}</script>\r\nAn", [required] = "2" }, default);
        Assert.DoesNotContain("\r", rendered.Subject);
        Assert.DoesNotContain("\n", rendered.Subject);
        Assert.DoesNotContain("<script>", rendered.HtmlContent);
        Assert.Contains("{{otp}}", rendered.HtmlContent); // user content is never recursively substituted
        Assert.DoesNotContain("Quy tắc OTP", rendered.HtmlContent);
        await Assert.ThrowsAsync<WarehouseConfigurationOperationException>(() => f.Service.UpdateConfigurationAsync(key,
            "{\"subject\":\"Warning\",\"body\":\"No required variable\"}", Guid.NewGuid(), default));
    }

    [Fact]
    public async Task Password_security_defaults_are_projected_without_database_seed_records()
    {
        var f = new Fixture();
        var configs = await f.Service.ListCurrentConfigurationsAsync(default);
        var policy = Assert.Single(configs, c => c.Key == FSCM.Application.Features.Identity.PasswordSecurityPolicy.Key);
        Assert.Equal(5, policy.Value.GetProperty("maxFailedAttempts").GetInt32());
        Assert.Equal(15, policy.Value.GetProperty("lockoutMinutes").GetInt32());
        Assert.Contains(configs, c => c.Key == EmailTemplates.FailedPasswordKey);
        Assert.Contains(configs, c => c.Key == EmailTemplates.AccountLockedKey);
        Assert.Empty(f.Store.Configurations);
    }

    [Theory]
    [InlineData(BackgroundJobSettings.DateTrackerKey, """{"enabled":true,"timeZone":"Asia/Ho_Chi_Minh","runAtLocalTime":"25:00"}""")]
    [InlineData(BackgroundJobSettings.DateTrackerKey, """{"enabled":true,"timeZone":"Missing/Zone","runAtLocalTime":"01:30"}""")]
    [InlineData(BackgroundJobSettings.InventoryOutboxKey, """{"enabled":true,"pollIntervalSeconds":0,"batchSize":50}""")]
    [InlineData(BackgroundJobSettings.InventoryOutboxKey, """{"enabled":true,"pollIntervalSeconds":15,"batchSize":501}""")]
    [InlineData(BackgroundJobSettings.OrderDeadlineKey, """{"enabled":true,"pollIntervalMinutes":61,"prepaidPaymentWindowDays":3}""")]
    [InlineData(BackgroundJobSettings.OrderDeadlineKey, """{"enabled":true,"pollIntervalMinutes":5,"prepaidPaymentWindowDays":0}""")]
    [InlineData(BackgroundJobSettings.OrderDeadlineKey, """{"enabled":true,"pollIntervalMinutes":5}""")]
    [InlineData(BackgroundJobSettings.AllocationRecoveryKey, """{"enabled":"true"}""")]
    [InlineData(BackgroundJobSettings.ProductionPlanningKey, """{"enabled":true,"period":"year"}""")]
    [InlineData(BackgroundJobSettings.ProductionPlanningKey, """{"enabled":true}""")]
    [InlineData(BackgroundJobSettings.ProductionPlanningKey, """{"fiscalYears":[]}""")]
    [InlineData(BackgroundJobSettings.ProductionPlanningKey, """{"enabled":true,"fiscalYears":[{"code":"FY2026","startDate":"2026-01-02","endDate":"2026-12-31","closingAt":"2027-01-05T17:00:00+07:00"}]}""")]
    [InlineData(BackgroundJobSettings.ProductionPlanningKey, """{"enabled":true,"fiscalYears":[{"code":"FY2026","startDate":"2026-01-01","endDate":"2026-12-31","closingAt":"2026-12-30T17:00:00+07:00"}]}""")]
    [InlineData(BackgroundJobSettings.ProductionPlanningKey, """{"enabled":true,"fiscalYears":[{"code":"FY2026","startDate":"2026-01-01","endDate":"2026-12-31"}]}""")]
    public async Task Invalid_job_settings_are_rejected_before_any_version_is_written(string key, string json)
    {
        var fixture = new Fixture();
        await Assert.ThrowsAsync<WarehouseConfigurationOperationException>(() =>
            fixture.Service.UpdateConfigurationsAsync([
                new(BusinessConfigurationKeys.OrderStepCartons, "2"), new(key, json)
            ], Guid.NewGuid(), default));
        Assert.Empty(fixture.Store.Configurations);
    }

    [Fact]
    public async Task Production_planning_saves_fiscal_years_and_protects_closed_years_from_modification()
    {
        var fixture = new Fixture();
        var reader = new BackgroundJobSettings(fixture.Store);
        var key = BackgroundJobSettings.ProductionPlanningKey;
        var pastClosing = Now.AddHours(-1).ToOffset(TimeSpan.FromHours(7)).ToString("O");
        var futureClosing = Now.AddYears(1).ToOffset(TimeSpan.FromHours(7)).ToString("O");

        await fixture.Service.UpdateConfigurationAsync(key,
            $$"""{"enabled":true,"fiscalYears":[{"code":"fy2025","startDate":"2025-01-01","endDate":"2025-12-31","closingAt":"{{pastClosing}}"}]}""",
            Guid.NewGuid(), default);
        var saved = await reader.ReadAsync<ProductionPlanningSettings>(key, default);
        Assert.True(saved.Enabled);
        Assert.Single(saved.FiscalYears!);

        // Updating an already-closed year fails with conflict, while adding an open year succeeds.
        await Assert.ThrowsAsync<WarehouseConfigurationOperationException>(() =>
            fixture.Service.UpdateConfigurationAsync(key, """{"enabled":true,"fiscalYears":[]}""", Guid.NewGuid(), default));
        await fixture.Service.UpdateConfigurationAsync(key,
            $$"""{"enabled":false,"fiscalYears":[{"code":"FY2025","startDate":"2025-01-01","endDate":"2025-12-31","closingAt":"{{pastClosing}}"},{"code":"FY2026","startDate":"2026-01-01","endDate":"2026-12-31","closingAt":"{{futureClosing}}"}]}""",
            Guid.NewGuid(), default);
        var expanded = await reader.ReadAsync<ProductionPlanningSettings>(key, default);
        Assert.False(expanded.Enabled);
        Assert.Equal(2, expanded.FiscalYears!.Length);
    }

    [Fact]
    public async Task Job_reader_observes_live_changes_and_preserves_configuration_history()
    {
        var fixture = new Fixture();
        var reader = new BackgroundJobSettings(fixture.Store);
        var actor = Guid.NewGuid();
        var first = await fixture.Service.UpdateConfigurationAsync(BackgroundJobSettings.InventoryOutboxKey,
            """{"enabled":false,"pollIntervalSeconds":15,"batchSize":50}""", actor, default);
        Assert.False((await reader.ReadAsync<InventoryOutboxSettings>(BackgroundJobSettings.InventoryOutboxKey, default)).Enabled);
        var second = await fixture.Service.UpdateConfigurationAsync(BackgroundJobSettings.InventoryOutboxKey,
            """{"enabled":true,"pollIntervalSeconds":1,"batchSize":500}""", actor, default);
        var live = await reader.ReadAsync<InventoryOutboxSettings>(BackgroundJobSettings.InventoryOutboxKey, default);
        Assert.True(live.Enabled);
        Assert.Equal(1, live.PollIntervalSeconds);
        Assert.Equal(500, live.BatchSize);
        Assert.Equal(first.Version + 1, second.Version);
        Assert.Equal(actor, second.UpdatedByUserId);
        Assert.Single(fixture.Store.Configurations, item => item.IsActive);
        Assert.Equal(2, fixture.Store.Configurations.Count);
    }

    [Fact]
    public async Task Missing_job_settings_fail_closed_instead_of_using_file_defaults()
    {
        var fixture = new Fixture();
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new BackgroundJobSettings(fixture.Store).ReadAsync<DateTrackerSettings>(
                BackgroundJobSettings.DateTrackerKey, default));
    }

    private static readonly DateTimeOffset Now = new(2026, 10, 13, 2, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Create_warehouse_persists_region_address_and_coordinates()
    {
        var fixture = new Fixture();

        var result = await fixture.Service.CreateWarehouseAsync(new SaveWarehouseData(
            "wh-td", "Kho Thủ Đức", fixture.RegionId,
            "Thành phố Thủ Đức, Thành phố Hồ Chí Minh", 10.848m, 106.772m,
            "dia-diem-thu-duc", 120),
            CancellationToken.None);

        Assert.Equal("WH-TD", result.Code);
        Assert.Equal(fixture.RegionId, result.RegionId);
        Assert.Equal(10.848m, result.Latitude);
        Assert.Equal(120, result.MinimumStockThresholdCartons);
        Assert.Single(fixture.Store.Warehouses);
        Assert.Single(fixture.Store.Locations);
    }

    [Fact]
    [Trait("Report5Case", "UT-Warehouse Config-UTCID01")]
    public async Task Two_active_warehouses_in_one_region_are_independent_peers_and_both_counted()
    {
        var fixture = new Fixture();

        var first = await fixture.Service.CreateWarehouseAsync(new(
            "WH-W1", "Kho W1", fixture.RegionId, "Địa chỉ kho W1", 10.8m, 106.7m, null, 10), default);
        var second = await fixture.Service.CreateWarehouseAsync(new(
            "WH-W2", "Kho W2", fixture.RegionId, "Địa chỉ kho W2", 10.9m, 106.8m, null, 10), default);
        var active = await fixture.Service.ListWarehousesAsync(includeInactive: false, default);

        Assert.NotEqual(first.Id, second.Id);
        Assert.Equal(2, active.Count);
        Assert.All(active, warehouse =>
        {
            Assert.Equal(fixture.RegionId, warehouse.RegionId);
            Assert.True(warehouse.IsActive);
        });
        Assert.Equal(["WH-W1", "WH-W2"], active.Select(item => item.Code).Order());
    }

    [Fact]
    [Trait("Report5Case", "UT-Warehouse Config-UTCID02")]
    public async Task Missing_or_unknown_region_is_rejected_and_no_hierarchy_contract_exists()
    {
        var fixture = new Fixture();

        var missing = await Assert.ThrowsAsync<WarehouseConfigurationOperationException>(() =>
            fixture.Service.CreateWarehouseAsync(new(
                "WH-MISSING", "Kho thiếu vùng", Guid.Empty, "Địa chỉ hợp lệ", 10.8m, 106.7m, null, 10), default));
        fixture.Store.RegionExists = false;
        var unknown = await Assert.ThrowsAsync<WarehouseConfigurationOperationException>(() =>
            fixture.Service.CreateWarehouseAsync(new(
                "WH-UNKNOWN", "Kho sai vùng", Guid.NewGuid(), "Địa chỉ hợp lệ", 10.8m, 106.7m, null, 10), default));

        Assert.Equal("validation_error", missing.Code);
        Assert.Equal("not_found", unknown.Code);
        Assert.Empty(fixture.Store.Warehouses);
        var acceptedFields = typeof(SaveWarehouseData).GetProperties().Select(property => property.Name).ToArray();
        Assert.DoesNotContain("ParentWarehouseId", acceptedFields);
        Assert.DoesNotContain("WarehouseType", acceptedFields);
        Assert.DoesNotContain("IsCentral", acceptedFields);
        Assert.Contains(nameof(SaveWarehouseData.RegionId), acceptedFields);
    }

    [Fact]
    public async Task Warehouse_detail_returns_only_active_warehouse_keepers()
    {
        var fixture = new Fixture();
        var warehouse = fixture.AddWarehouse();
        fixture.Store.Keepers.Add(new WarehouseKeeperView(
            warehouse.Id, Guid.NewGuid(), "Nguyễn Văn Kho", "thukho@example.test"));

        var result = await fixture.Service.GetWarehouseAsync(warehouse.Id, CancellationToken.None);

        var keeper = Assert.Single(result.Keepers);
        Assert.Equal("Nguyễn Văn Kho", keeper.FullName);
    }

    [Fact]
    public async Task Transit_rules_reject_overlapping_distance_ranges()
    {
        var fixture = new Fixture();
        var warehouse = fixture.AddWarehouse();

        var exception = await Assert.ThrowsAsync<WarehouseConfigurationOperationException>(() =>
            fixture.Service.ReplaceTransitRulesAsync(warehouse.Id,
            [
                new TransitTimeRuleData(0, 10_000, 60, 1_440, 150_000m, 20_000),
                new TransitTimeRuleData(10_000, 20_000, 60, 2_880, 250_000m, 20_000)
            ], CancellationToken.None));

        Assert.Equal("validation_error", exception.Code);
        Assert.Empty(fixture.Store.TransitRules);
    }

    [Fact]
    public async Task Transit_rule_replacement_versions_history_and_identical_retry_is_idempotent()
    {
        var fixture = new Fixture();
        var warehouse = fixture.AddWarehouse();
        var definitions = new[] { new TransitTimeRuleData(0, 20_000, 60, 120, 180_000m, 20_000) };

        var first = await fixture.Service.ReplaceTransitRulesAsync(warehouse.Id, definitions, CancellationToken.None);
        var retry = await fixture.Service.ReplaceTransitRulesAsync(warehouse.Id, definitions, CancellationToken.None);

        Assert.Equal(1, first.Single().Version);
        Assert.Equal(first.Single().Id, retry.Single().Id);
        Assert.Single(fixture.Store.TransitRules);
    }

    [Fact]
    public async Task Setting_mlor_closes_previous_rule_and_keeps_history()
    {
        var fixture = new Fixture();
        var retailer = fixture.AddRetailer();
        var product = fixture.AddProduct();
        var previous = fixture.AddMlor(retailer.Id, product.Id, 0.2m);

        var result = await fixture.Service.SetMlorAsync(
            retailer.Id, null, product.Id, 0.3m, 48, Guid.NewGuid(), CancellationToken.None);

        Assert.False(previous.IsActive);
        Assert.Equal(Now, previous.EffectiveTo);
        Assert.Equal(0.3m, result.MinimumLifeRatio);
        Assert.Equal(2, fixture.Store.Mlors.Count);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task Mlor_ratio_must_be_strictly_between_zero_and_one(decimal ratio)
    {
        var fixture = new Fixture();
        var exception = await Assert.ThrowsAsync<WarehouseConfigurationOperationException>(() =>
            fixture.Service.SetMlorAsync(fixture.AddRetailer().Id, null, fixture.AddProduct().Id,
                ratio, null, Guid.NewGuid(), CancellationToken.None));
        Assert.Equal("validation_error", exception.Code);
    }

    [Fact]
    public async Task Deactivating_mlor_preserves_history_and_writes_audit()
    {
        var fixture = new Fixture();
        var mlor = fixture.AddMlor(fixture.AddRetailer().Id, fixture.AddProduct().Id, 0.3m);
        var actorId = Guid.NewGuid();

        await fixture.Service.DeactivateMlorAsync(mlor.Id, actorId, CancellationToken.None);

        Assert.False(mlor.IsActive);
        Assert.Equal(Now, mlor.EffectiveTo);
        var audit = Assert.Single(fixture.Store.AuditLogs);
        Assert.Equal("RetailerMlorRuleDeactivated", audit.Action);
        Assert.Equal(actorId, audit.UserAccountId);
    }

    [Fact]
    public async Task Configuration_change_creates_new_version_and_deactivates_previous()
    {
        var fixture = new Fixture();
        var userId = Guid.NewGuid();

        var first = await fixture.Service.UpdateConfigurationAsync(
            BusinessConfigurationKeys.ServiceRadiusMeters, "20000", userId, CancellationToken.None);
        var second = await fixture.Service.UpdateConfigurationAsync(
            BusinessConfigurationKeys.ServiceRadiusMeters, "25000", userId, CancellationToken.None);

        Assert.Equal(1, first.Version);
        Assert.Equal(2, second.Version);
        Assert.False(fixture.Store.Configurations.Single(item => item.Version == 1).IsActive);
        Assert.True(fixture.Store.Configurations.Single(item => item.Version == 2).IsActive);
    }

    [Theory]
    [InlineData("{\"expiry\":0.5,\"distance\":0.4,\"coverage\":0.2}")]
    [InlineData("{\"expiry\":0.3333,\"distance\":0.3333,\"coverage\":0.3333}")]
    [InlineData("{\"expiry\":0.3334,\"distance\":0.3334,\"coverage\":0.3333}")]
    public async Task Allocation_weights_must_sum_to_one(string weights)
    {
        var fixture = new Fixture();

        var exception = await Assert.ThrowsAsync<WarehouseConfigurationOperationException>(() =>
            fixture.Service.UpdateConfigurationAsync(BusinessConfigurationKeys.AllocationWeights,
                weights, Guid.NewGuid(), CancellationToken.None));

        Assert.Equal("validation_error", exception.Code);
        Assert.Empty(fixture.Store.Configurations);
    }

    [Fact]
    public async Task Sales_kpi_configuration_requires_positive_targets_and_weights_summing_to_one()
    {
        var fixture = new Fixture();
        const string invalid = """
            {"successfulOrdersTarget":15,"retailersServedTarget":5,"newRetailersTarget":1,
             "promotionRevenueRatioMaximum":0.05,"successfulOrdersWeight":0.5,
             "retailersServedWeight":0.3,"newRetailersWeight":0.2,"promotionRevenueRatioWeight":0.2}
            """;

        var exception = await Assert.ThrowsAsync<WarehouseConfigurationOperationException>(() =>
            fixture.Service.UpdateConfigurationAsync(BusinessConfigurationKeys.SalesKpi,
                invalid, Guid.NewGuid(), CancellationToken.None));

        Assert.Equal("validation_error", exception.Code);
        Assert.Empty(fixture.Store.Configurations);
    }

    [Theory]
    [InlineData(BusinessConfigurationKeys.ServiceRadiusMeters, "true")]
    [InlineData(BusinessConfigurationKeys.DefaultMlorRatio, "\"0.2\"")]
    [InlineData(BusinessConfigurationKeys.OrderStepCartons, "0")]
    [InlineData(BusinessConfigurationKeys.OrderStepCartons, "1.5")]
    [InlineData(BusinessConfigurationKeys.OrderStepCartons, "null")]
    [InlineData(BusinessConfigurationKeys.AllocationWeights, "{\"expiry\":\"0.5\",\"distance\":0.3,\"coverage\":0.2}")]
    [InlineData(BusinessConfigurationKeys.AllocationWeights, "{\"expiry\":79228162514264337593543950335,\"distance\":79228162514264337593543950335,\"coverage\":0}")]
    [InlineData(FSCM.Application.Features.Identity.PasswordResetPolicy.Key, "{\"resendCooldownSeconds\":29,\"linkLifetimeMinutes\":30}")]
    [InlineData(FSCM.Application.Features.Identity.PasswordResetPolicy.Key, "{\"resendCooldownSeconds\":3601,\"linkLifetimeMinutes\":30}")]
    [InlineData(FSCM.Application.Features.Identity.PasswordResetPolicy.Key, "{\"resendCooldownSeconds\":60,\"linkLifetimeMinutes\":4}")]
    [InlineData(FSCM.Application.Features.Identity.PasswordResetPolicy.Key, "{\"resendCooldownSeconds\":60,\"linkLifetimeMinutes\":1441}")]
    [InlineData(FSCM.Application.Features.Identity.PasswordResetPolicy.Key, "{\"resendCooldownSeconds\":60}")]
    [InlineData(FSCM.Application.Features.Identity.PasswordResetPolicy.Key, "{}")]
    [InlineData(EmailTemplates.PasswordResetKey, "{\"subject\":\"Reset\",\"body\":\"Xin chào {{recipientName}}\"}")]
    [InlineData(EmailTemplates.PasswordResetKey, "{\"subject\":\"Reset\",\"body\":\"{{resetLink}} {{otp}}\"}")]
    public async Task Invalid_configuration_types_return_validation_without_creating_a_version(string key, string json)
    {
        var f = new Fixture();
        var error = await Assert.ThrowsAsync<WarehouseConfigurationOperationException>(() => f.Service.UpdateConfigurationAsync(key, json, Guid.NewGuid(), CancellationToken.None));
        Assert.Equal("validation_error", error.Code);
        Assert.Empty(f.Store.Configurations);
    }

    [Fact]
    public async Task Password_reset_email_uses_the_saved_template_without_the_otp_footer()
    {
        var f = new Fixture();
        await f.Service.UpdateConfigurationAsync(EmailTemplates.PasswordResetKey,
            "{\"subject\":\"Đặt lại cho {{recipientName}}\",\"body\":\"Mở {{resetLink}} trong {{resetLifetimeMinutes}} phút\"}",
            Guid.NewGuid(), default);

        var email = await EmailTemplates.RenderAsync(f.Store, EmailTemplates.PasswordResetKey,
            new Dictionary<string, string>
            {
                ["recipientName"] = "<An>", ["resetLink"] = "https://fscm.test/reset-password?token=a&b",
                ["resetLifetimeMinutes"] = "30"
            }, default);

        Assert.Equal("Đặt lại cho <An>", email.Subject);
        Assert.Contains("<a href=\"https://fscm.test/reset-password?token=a&amp;b\">", email.HtmlContent);
        Assert.Contains("trong 30 ph", email.HtmlContent);
        Assert.DoesNotContain("Quy tắc OTP", email.HtmlContent);
    }

    [Theory]
    [InlineData("Invalid/Zone", "0", "[\"06:00\"]")]
    [InlineData("Asia/Ho_Chi_Minh", "\"0\"", "[\"06:00\"]")]
    [InlineData("Asia/Ho_Chi_Minh", "0", "[\"06:00\",\"06:00\"]")]
    [InlineData("Asia/Ho_Chi_Minh", "0", "[\"6am\"]")]
    public async Task Eta_rejects_invalid_timezone_type_and_duplicate_slots(string zone, string preparation, string slots)
    {
        var f = new Fixture();
        var json = $"{{\"timeZone\":\"{zone}\",\"preparationMinutes\":{preparation},\"bufferMinutes\":0,\"dispatchSlotsLocalTime\":{slots}}}";
        var error = await Assert.ThrowsAsync<WarehouseConfigurationOperationException>(() => f.Service.UpdateConfigurationAsync(BusinessConfigurationKeys.EtaSchedule, json, Guid.NewGuid(), CancellationToken.None));
        Assert.Equal("validation_error", error.Code);
        Assert.Empty(f.Store.Configurations);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task Warehouse_requires_an_existing_active_region(bool exists, bool active)
    {
        var f = new Fixture();
        f.Store.RegionExists = exists; f.Store.RegionActive = active;
        await Assert.ThrowsAsync<WarehouseConfigurationOperationException>(() => f.Service.CreateWarehouseAsync(
            new("WH-TD", "Kho Thủ Đức", f.RegionId, "Thành phố Thủ Đức", 10, 106, null, 0), CancellationToken.None));
        Assert.Empty(f.Store.Warehouses);
        var warehouse = f.AddWarehouse(); warehouse.IsActive = false;
        await Assert.ThrowsAsync<WarehouseConfigurationOperationException>(() => f.Service.SetWarehouseStatusAsync(warehouse.Id, true, CancellationToken.None));
        Assert.False(warehouse.IsActive);
    }

    [Fact]
    public async Task Configuration_batch_validates_every_entry_before_mutating_current_versions()
    {
        var f = new Fixture();
        await f.Service.UpdateConfigurationAsync(BusinessConfigurationKeys.ServiceRadiusMeters, "20000", Guid.NewGuid(), default);
        var original = f.Store.Configurations.Single();
        await Assert.ThrowsAsync<WarehouseConfigurationOperationException>(() => f.Service.UpdateConfigurationsAsync(
            [new(BusinessConfigurationKeys.ServiceRadiusMeters, "35000"), new(BusinessConfigurationKeys.OrderStepCartons, "0")], Guid.NewGuid(), default));
        Assert.True(original.IsActive);
        Assert.Single(f.Store.Configurations);
        Assert.Equal("20000", original.ConfigValue);
    }

    [Fact]
    public async Task Configuration_batch_saves_once_and_retries_identical_values_without_new_versions()
    {
        var f = new Fixture();
        ConfigurationValueData[] entries = [new(BusinessConfigurationKeys.ServiceRadiusMeters, "35000"), new(BusinessConfigurationKeys.OrderStepCartons, "2")];
        var results = await f.Service.UpdateConfigurationsAsync(entries, Guid.NewGuid(), default);
        Assert.Equal(1, f.Store.SaveCount);
        Assert.Equal(2, results.Count);
        Assert.Single(results.Select(result => result.EffectiveFrom).Distinct());
        await f.Service.UpdateConfigurationsAsync(entries, Guid.NewGuid(), default);
        Assert.Equal(2, f.Store.Configurations.Count);
        await Assert.ThrowsAsync<WarehouseConfigurationOperationException>(() => f.Service.UpdateConfigurationsAsync([entries[0], entries[0]], Guid.NewGuid(), default));
    }

    private sealed class Fixture
    {
        public Guid RegionId { get; } = Guid.NewGuid();
        public Fixture()
        {
            Store = new InMemoryStore();
            Service = new WarehouseConfigurationService(Store, new TestTimeProvider(Now));
        }

        public InMemoryStore Store { get; }
        public WarehouseConfigurationService Service { get; }

        public Warehouse AddWarehouse()
        {
            var warehouse = new Warehouse
            {
                Id = Guid.NewGuid(),
                Code = "WH-CC",
                Name = "Kho Củ Chi",
                RegionId = RegionId,
                Address = "Huyện Củ Chi, Thành phố Hồ Chí Minh",
                IsActive = true,
                CreatedAt = Now,
                UpdatedAt = Now
            };
            Store.Warehouses.Add(warehouse);
            return warehouse;
        }

        public Retailer AddRetailer()
        {
            var retailer = new Retailer { Id = Guid.NewGuid(), Code = "10004127", Name = "Cửa hàng An Phú" };
            Store.Retailers.Add(retailer);
            return retailer;
        }

        public Product AddProduct()
        {
            var product = new Product { Id = Guid.NewGuid(), Sku = "SKU001", Name = "Sữa tươi", ShelfLifeHours = 168 };
            Store.Products.Add(product);
            return product;
        }

        public RetailerProductMlor AddMlor(Guid retailerId, Guid productId, decimal ratio)
        {
            var mlor = new RetailerProductMlor
            {
                Id = Guid.NewGuid(),
                RetailerId = retailerId,
                ProductId = productId,
                MinimumLifeRatio = ratio,
                EffectiveFrom = Now.AddDays(-10),
                IsActive = true
            };
            Store.Mlors.Add(mlor);
            return mlor;
        }
    }

    private sealed class TestTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    internal sealed class InMemoryStore : IWarehouseConfigurationStore
    {
        public List<Warehouse> Warehouses { get; } = [];
        public List<MapLocation> Locations { get; } = [];
        public List<TransitTimeRule> TransitRules { get; } = [];
        public List<RetailerProductMlor> Mlors { get; } = [];
        public List<Retailer> Retailers { get; } = [];
        public List<Product> Products { get; } = [];
        public List<ProductCategory> Categories { get; } = [];
        public List<SystemConfiguration> Configurations { get; } = [];
        public List<AuditLog> AuditLogs { get; } = [];
        public List<WarehouseKeeperView> Keepers { get; } = [];

        public Task<IReadOnlyCollection<WarehouseView>> ListWarehousesAsync(bool includeInactive, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyCollection<WarehouseView>>(Warehouses.Where(item => includeInactive || item.IsActive)
                .Select(item => new WarehouseView(item, Locations.SingleOrDefault(location => location.WarehouseId == item.Id))).ToArray());
        public Task<WarehouseView?> FindWarehouseViewAsync(Guid id, CancellationToken cancellationToken)
        {
            var item = Warehouses.SingleOrDefault(candidate => candidate.Id == id);
            return Task.FromResult(item is null ? null : new WarehouseView(item, Locations.SingleOrDefault(location => location.WarehouseId == id)));
        }
        public bool RegionExists { get; set; } = true;
        public bool RegionActive { get; set; } = true;
        public Task<Region?> FindRegionAsync(Guid regionId, CancellationToken cancellationToken) =>
            Task.FromResult<Region?>(RegionExists ? new Region { Id = regionId, IsActive = RegionActive } : null);
        public Task<Warehouse?> FindWarehouseAsync(Guid id, CancellationToken cancellationToken) => Task.FromResult(Warehouses.SingleOrDefault(item => item.Id == id));
        public Task<Warehouse?> FindWarehouseByCodeAsync(string code, CancellationToken cancellationToken) => Task.FromResult(Warehouses.SingleOrDefault(item => item.Code == code));
        public Task<MapLocation?> FindWarehouseLocationAsync(Guid id, CancellationToken cancellationToken) => Task.FromResult(Locations.SingleOrDefault(item => item.WarehouseId == id));
        public Task<IReadOnlyCollection<WarehouseKeeperView>> ListActiveWarehouseKeepersAsync(
            IReadOnlyCollection<Guid> warehouseIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyCollection<WarehouseKeeperView>>(
                Keepers.Where(item => warehouseIds.Contains(item.WarehouseId)).ToArray());
        public void AddWarehouse(Warehouse item) => Warehouses.Add(item);
        public void AddLocation(MapLocation item) => Locations.Add(item);
        public Task<IReadOnlyCollection<TransitTimeRule>> ListTransitRulesAsync(Guid id, bool includeInactive, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyCollection<TransitTimeRule>>(TransitRules.Where(item => item.WarehouseId == id && (includeInactive || item.IsActive)).ToArray());
        public Task<IReadOnlyCollection<TransitTimeRule>> ListTransitRulesAsync(IReadOnlyCollection<Guid> ids, bool includeInactive, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyCollection<TransitTimeRule>>(TransitRules.Where(item => ids.Contains(item.WarehouseId) && (includeInactive || item.IsActive)).ToArray());
        public void AddTransitRules(IEnumerable<TransitTimeRule> items) => TransitRules.AddRange(items);
        public Task<IReadOnlyCollection<MlorView>> ListMlorAsync(
            Guid? retailerId, Guid? productCategoryId, Guid? productId,
            bool includeInactive, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyCollection<MlorView>>(Mlors.Where(item =>
                (!retailerId.HasValue || item.RetailerId == retailerId) &&
                (!productCategoryId.HasValue || item.ProductCategoryId == productCategoryId) &&
                (!productId.HasValue || item.ProductId == productId) &&
                (includeInactive || item.IsActive)).Select(item =>
            {
                var retailer = Retailers.Single(value => value.Id == item.RetailerId);
                var category = Categories.SingleOrDefault(value => value.Id == item.ProductCategoryId);
                var product = Products.SingleOrDefault(value => value.Id == item.ProductId);
                return new MlorView(item, retailer.Code, retailer.Name,
                    category?.Code, category?.Name, product?.Sku, product?.Name);
            }).ToArray());
        public Task<RetailerProductMlor?> FindActiveMlorAsync(
            Guid retailerId, Guid? productCategoryId, Guid? productId, CancellationToken cancellationToken) =>
            Task.FromResult(Mlors.SingleOrDefault(item => item.RetailerId == retailerId &&
                item.ProductCategoryId == productCategoryId && item.ProductId == productId && item.IsActive));
        public Task<RetailerProductMlor?> FindMlorAsync(Guid mlorId, CancellationToken cancellationToken) =>
            Task.FromResult(Mlors.SingleOrDefault(item => item.Id == mlorId));
        public Task<Retailer?> FindRetailerAsync(Guid id, CancellationToken cancellationToken) => Task.FromResult(Retailers.SingleOrDefault(item => item.Id == id));
        public Task<Product?> FindProductAsync(Guid id, CancellationToken cancellationToken) => Task.FromResult(Products.SingleOrDefault(item => item.Id == id));
        public Task<ProductCategory?> FindCategoryAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult(Categories.SingleOrDefault(item => item.Id == id));
        public void AddMlor(RetailerProductMlor item) => Mlors.Add(item);
        public void AddAuditLog(AuditLog item) => AuditLogs.Add(item);
        public Task<IReadOnlyCollection<SystemConfiguration>> ListCurrentConfigurationsAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyCollection<SystemConfiguration>>(Configurations.Where(item => item.IsActive).ToArray());
        public Task<IReadOnlyCollection<SystemConfiguration>> ListConfigurationHistoryAsync(string key, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyCollection<SystemConfiguration>>(Configurations.Where(item => item.ConfigKey == key).ToArray());
        public Task<SystemConfiguration?> FindCurrentConfigurationAsync(string key, CancellationToken cancellationToken) => Task.FromResult(Configurations.SingleOrDefault(item => item.ConfigKey == key && item.IsActive));
        public void AddConfiguration(SystemConfiguration item) => Configurations.Add(item);
        public int SaveCount { get; private set; }
        public Task SaveChangesAsync(CancellationToken cancellationToken) { SaveCount++; return Task.CompletedTask; }
    }
}
