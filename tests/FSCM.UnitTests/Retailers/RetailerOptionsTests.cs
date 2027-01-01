using System.Text.Json;
using FSCM.Application.Features.Retailers;
using FSCM.Application.Features.WarehouseConfiguration;

namespace FSCM.UnitTests.Retailers;

[Trait("ProductionMethod", "RetailerService.ModelTypesAsync(CancellationToken cancellationToken)")]
public sealed class RetailerModelTypesTests
{
    [Fact, Trait("CaseId", "RETAILER-SERVICE-MODELTYPES-01"), Trait("Classification", "N")]
    public async Task Missing_configuration_returns_the_four_current_default_models()
    {
        using var f = new RetailerFixture(); var result = await f.Service.ModelTypesAsync(f.Token); Assert.Equal(new[] { "GroceryStore", "MiniSupermarket", "ConvenienceStore", "MarketStall" }, result.Select(o => o.Code)); Assert.Equal(new[] { "Tạp hóa", "Siêu thị mini", "Cửa hàng tiện lợi", "Sạp chợ" }, result.Select(o => o.Label)); Assert.All(result, o => Assert.True(o.Enabled)); Assert.Equal(RetailerTypeSettings.Key, Assert.Single(f.Store.Calls).Argument); f.NoWrites();
    }

    [Fact, Trait("CaseId", "RETAILER-SERVICE-MODELTYPES-02"), Trait("Classification", "N")]
    public async Task Configured_model_order_and_disabled_rows_are_preserved_while_labels_are_trimmed()
    {
        using var f = new RetailerFixture(); f.Config(RetailerTypeSettings.Key, "[{\"code\":\"Z\",\"label\":\" Zebra \",\"enabled\":true},{\"code\":\"A\",\"label\":\"Alpha\",\"enabled\":false}]"); var result = await f.Service.ModelTypesAsync(f.Token); Assert.Equal(new[] { "Z", "A" }, result.Select(o => o.Code)); Assert.Equal(new[] { "Zebra", "Alpha" }, result.Select(o => o.Label)); Assert.Equal(new[] { true, false }, result.Select(o => o.Enabled)); f.NoWrites();
    }

    [Fact, Trait("CaseId", "RETAILER-SERVICE-MODELTYPES-03"), Trait("Classification", "A")]
    public async Task Enabled_flag_encoded_as_text_is_rejected_without_writing_defaults()
    {
        using var f = new RetailerFixture(); f.Config(RetailerTypeSettings.Key, "[{\"code\":\"CUSTOM\",\"label\":\"Custom\",\"enabled\":\"true\"}]");
        var error = await Assert.ThrowsAsync<WarehouseConfigurationOperationException>(() => f.Service.ModelTypesAsync(f.Token));
        Assert.Equal("validation_error", error.Code);
        Assert.Equal("Cần 1–50 mô hình có mã và tên riêng, tên tối đa 100 ký tự và ít nhất một mô hình được bật.", error.Message); f.NoWrites();
    }

    [Fact, Trait("CaseId", "RETAILER-SERVICE-MODELTYPES-04"), Trait("Classification", "A")]
    public async Task Object_instead_of_model_array_is_rejected()
    {
        using var f = new RetailerFixture(); f.Config(RetailerTypeSettings.Key, "{}"); var error = await Assert.ThrowsAsync<WarehouseConfigurationOperationException>(() => f.Service.ModelTypesAsync(f.Token)); Assert.Equal("validation_error", error.Code); Assert.Equal("Cần 1–50 mô hình có mã và tên riêng, tên tối đa 100 ký tự và ít nhất một mô hình được bật.", error.Message); f.NoWrites();
    }

    [Fact, Trait("CaseId", "RETAILER-SERVICE-MODELTYPES-05"), Trait("Classification", "A")]
    public async Task Model_codes_must_be_unique_case_insensitively()
    {
        using var f = new RetailerFixture(); f.Config(RetailerTypeSettings.Key, "[{\"code\":\"A\",\"label\":\"Alpha\",\"enabled\":true},{\"code\":\"a\",\"label\":\"Other\",\"enabled\":true}]"); var error = await Assert.ThrowsAsync<WarehouseConfigurationOperationException>(() => f.Service.ModelTypesAsync(f.Token)); Assert.Equal("validation_error", error.Code); Assert.Equal("Cần 1–50 mô hình có mã và tên riêng, tên tối đa 100 ký tự và ít nhất một mô hình được bật.", error.Message); f.NoWrites();
    }

    [Fact, Trait("CaseId", "RETAILER-SERVICE-MODELTYPES-06"), Trait("Classification", "B")]
    public async Task Zero_models_is_rejected()
    {
        using var f = new RetailerFixture(); f.Config(RetailerTypeSettings.Key, "[]"); var error = await Assert.ThrowsAsync<WarehouseConfigurationOperationException>(() => f.Service.ModelTypesAsync(f.Token)); Assert.Equal("validation_error", error.Code); Assert.Equal("Cần 1–50 mô hình có mã và tên riêng, tên tối đa 100 ký tự và ít nhất một mô hình được bật.", error.Message); f.NoWrites();
    }

    [Fact, Trait("CaseId", "RETAILER-SERVICE-MODELTYPES-07"), Trait("Classification", "B")]
    public async Task Exactly_50_distinct_models_are_accepted()
    {
        using var f = new RetailerFixture(); var rows = Enumerable.Range(0, 50).Select(i => new { code = $"M{i:00}", label = $"Model {i:00}", enabled = true }).ToArray(); f.Config(RetailerTypeSettings.Key, JsonSerializer.Serialize(rows)); var result = await f.Service.ModelTypesAsync(f.Token); Assert.Equal(50, result.Count); Assert.Equal("M00", result[0].Code); Assert.Equal("M49", result[49].Code); Assert.All(result, o => Assert.True(o.Enabled)); f.NoWrites();
    }

    [Fact, Trait("CaseId", "RETAILER-SERVICE-MODELTYPES-08"), Trait("Classification", "B")]
    public async Task Model_count_51_is_rejected()
    {
        using var f = new RetailerFixture(); var rows = Enumerable.Range(0, 51).Select(i => new { code = $"M{i:00}", label = $"Model {i:00}", enabled = true }); f.Config(RetailerTypeSettings.Key, JsonSerializer.Serialize(rows)); var error = await Assert.ThrowsAsync<WarehouseConfigurationOperationException>(() => f.Service.ModelTypesAsync(f.Token)); Assert.Equal("validation_error", error.Code); Assert.Equal("Cần 1–50 mô hình có mã và tên riêng, tên tối đa 100 ký tự và ít nhất một mô hình được bật.", error.Message); f.NoWrites();
    }

    [Fact, Trait("CaseId", "RETAILER-SERVICE-MODELTYPES-09"), Trait("Classification", "B")]
    public async Task Model_code_at_30_characters_is_accepted()
    {
        using var f = new RetailerFixture(); var code = new string('A', 30); f.Config(RetailerTypeSettings.Key, JsonSerializer.Serialize(new[] { new { code, label = "Model", enabled = true } })); var result = Assert.Single(await f.Service.ModelTypesAsync(f.Token)); Assert.Equal(code, result.Code); Assert.Equal("Model", result.Label); Assert.True(result.Enabled); f.NoWrites();
    }

    [Fact, Trait("CaseId", "RETAILER-SERVICE-MODELTYPES-10"), Trait("Classification", "B")]
    public async Task Model_code_at_31_characters_is_rejected()
    {
        using var f = new RetailerFixture(); var code = new string('A', 31); f.Config(RetailerTypeSettings.Key, JsonSerializer.Serialize(new[] { new { code, label = "Model", enabled = true } })); var error = await Assert.ThrowsAsync<WarehouseConfigurationOperationException>(() => f.Service.ModelTypesAsync(f.Token)); Assert.Equal("validation_error", error.Code); Assert.Equal("Cần 1–50 mô hình có mã và tên riêng, tên tối đa 100 ký tự và ít nhất một mô hình được bật.", error.Message); f.NoWrites();
    }

}

[Trait("ProductionMethod", "RetailerService.CreditTermDaysAsync(CancellationToken cancellationToken)")]
public sealed class RetailerCreditTermDaysTests
{
    [Fact, Trait("CaseId", "RETAILER-SERVICE-CREDITTERMDAYS-01"), Trait("Classification", "N")]
    public async Task Missing_allowed_and_disabled_settings_returns_the_current_sorted_defaults()
    {
        using var f = new RetailerFixture(); Assert.Equal(new[] { 0, 7, 14, 30 }, await f.Service.CreditTermDaysAsync(f.Token)); Assert.Equal(new[] { BusinessConfigurationKeys.RetailerCreditTermDays, BusinessConfigurationKeys.DisabledCreditTermDays }, f.Store.Calls.Select(c => c.Argument)); f.NoWrites();
    }

    [Fact, Trait("CaseId", "RETAILER-SERVICE-CREDITTERMDAYS-02"), Trait("Classification", "N")]
    public async Task Configured_terms_are_deduplicated_sorted_and_filtered_by_disabled_values()
    {
        using var f = new RetailerFixture(); f.Config(BusinessConfigurationKeys.RetailerCreditTermDays, "[30,7,7,14,0]"); f.Config(BusinessConfigurationKeys.DisabledCreditTermDays, "[14]"); Assert.Equal(new[] { 0, 7, 30 }, await f.Service.CreditTermDaysAsync(f.Token)); f.NoWrites();
    }

    [Fact, Trait("CaseId", "RETAILER-SERVICE-CREDITTERMDAYS-03"), Trait("Classification", "N")]
    public async Task Disabled_setting_alone_filters_the_default_term_set()
    {
        using var f = new RetailerFixture(); f.Config(BusinessConfigurationKeys.DisabledCreditTermDays, "[7,30]"); Assert.Equal(new[] { 0, 14 }, await f.Service.CreditTermDaysAsync(f.Token)); f.NoWrites();
    }

    [Fact, Trait("CaseId", "RETAILER-SERVICE-CREDITTERMDAYS-04"), Trait("Classification", "A")]
    public async Task Configuration_lookup_failure_propagates()
    {
        using var f = new RetailerFixture(); var failure = new IOException("credit terms unavailable"); f.Store.Failure = failure; f.Store.FailingMethod = "FindCurrentConfigurationAsync"; Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => f.Service.CreditTermDaysAsync(f.Token))); Assert.Single(f.Store.Calls); f.NoWrites();
    }

    [Fact, Trait("CaseId", "RETAILER-SERVICE-CREDITTERMDAYS-05"), Trait("Classification", "A")]
    public async Task Noninteger_allowed_term_values_are_not_silently_coerced()
    {
        using var f = new RetailerFixture(); f.Config(BusinessConfigurationKeys.RetailerCreditTermDays, "[\"7\"]"); await Assert.ThrowsAnyAsync<JsonException>(() => f.Service.CreditTermDaysAsync(f.Token)); f.NoWrites();
    }

    [Fact, Trait("CaseId", "RETAILER-SERVICE-CREDITTERMDAYS-06"), Trait("Classification", "A")]
    public async Task Nonarray_disabled_setting_is_not_silently_ignored()
    {
        using var f = new RetailerFixture(); f.Config(BusinessConfigurationKeys.DisabledCreditTermDays, "{}"); await Assert.ThrowsAnyAsync<JsonException>(() => f.Service.CreditTermDaysAsync(f.Token)); f.NoWrites();
    }

    [Fact, Trait("CaseId", "RETAILER-SERVICE-CREDITTERMDAYS-07"), Trait("Classification", "B")]
    public async Task Zero_allowed_terms_returns_an_empty_option_set()
    {
        using var f = new RetailerFixture(); f.Config(BusinessConfigurationKeys.RetailerCreditTermDays, "[]"); Assert.Empty(await f.Service.CreditTermDaysAsync(f.Token)); f.NoWrites();
    }

    [Fact, Trait("CaseId", "RETAILER-SERVICE-CREDITTERMDAYS-08"), Trait("Classification", "B")]
    public async Task Disabling_every_default_term_leaves_zero_options()
    {
        using var f = new RetailerFixture(); f.Config(BusinessConfigurationKeys.DisabledCreditTermDays, "[0,7,14,30]"); Assert.Empty(await f.Service.CreditTermDaysAsync(f.Token)); f.NoWrites();
    }
    [Fact, Trait("CaseId", "RETAILER-SERVICE-CREDITTERMDAYS-09"), Trait("Classification", "A")]
    public async Task Failure_reading_disabled_terms_does_not_return_the_unfiltered_allowed_terms()
    {
        using var f = new RetailerFixture(); var error = new IOException("disabled terms unavailable");
        f.Store.FailingMethod = "FindCurrentConfigurationAsync"; f.Store.FailingArgument = BusinessConfigurationKeys.DisabledCreditTermDays; f.Store.Failure = error;
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.Service.CreditTermDaysAsync(f.Token)));
        Assert.Equal(new[] { BusinessConfigurationKeys.RetailerCreditTermDays, BusinessConfigurationKeys.DisabledCreditTermDays }, f.Store.Calls.Select(c => c.Argument)); f.NoWrites();
    }
    [Fact, Trait("CaseId", "RETAILER-SERVICE-CREDITTERMDAYS-10"), Trait("Classification", "B")]
    public async Task JSON_null_allowed_terms_are_not_interpreted_as_a_missing_configuration_row()
    {
        using var f = new RetailerFixture(); f.Config(BusinessConfigurationKeys.RetailerCreditTermDays, "null");
        var error = await Assert.ThrowsAsync<ArgumentNullException>(() => f.Service.CreditTermDaysAsync(f.Token));
        Assert.Equal("first", error.ParamName); Assert.Equal(2, f.Store.Calls.Count); f.NoWrites();
    }

}
