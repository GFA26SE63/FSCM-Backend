using System.Text.Json;
using FSCM.Application.Features.Retailers;
using FSCM.Application.Features.WarehouseConfiguration;
namespace FSCM.UnitTests.Retailers;

[Trait("ProductionMethod", "RetailerTypeSettings.Parse(JsonElement value)")]
public sealed class RetailerTypeParsingTests
{
    private static IReadOnlyList<RetailerModelOption> Parse(string json)
    { using var document = JsonDocument.Parse(json); return RetailerTypeSettings.Parse(document.RootElement); }
    private static void Invalid(string json)
    { var error = Assert.Throws<WarehouseConfigurationOperationException>(() => Parse(json)); Assert.Equal("validation_error", error.Code); Assert.Equal("Cần 1–50 mô hình có mã và tên riêng, tên tối đa 100 ký tự và ít nhất một mô hình được bật.", error.Message); }
    [Fact, Trait("CaseId", "RETAILER-TYPE-PARSE-01"), Trait("Classification", "N")]
    public void Trims_labels_and_preserves_order_and_disabled_options()
    { Assert.Equal(new[] { new RetailerModelOption("Shop", "Shop", true), new RetailerModelOption("Mini", "Mini market", false) }, Parse("[{\"code\":\"Shop\",\"label\":\" Shop \",\"enabled\":true},{\"code\":\"Mini\",\"label\":\" Mini market \",\"enabled\":false}]")); }
    [Fact, Trait("CaseId", "RETAILER-TYPE-PARSE-02"), Trait("Classification", "N")]
    public void Custom_code_can_contain_digits_hyphens_and_underscores_after_the_initial_letter()
    { Assert.Equal(new RetailerModelOption("Shop_2-A", "Custom", true), Assert.Single(Parse("[{\"code\":\"Shop_2-A\",\"label\":\"Custom\",\"enabled\":true}]"))); }
    [Fact, Trait("CaseId", "RETAILER-TYPE-PARSE-03"), Trait("Classification", "A")]
    public void Duplicate_codes_are_rejected_case_insensitively()
        => Invalid("[{\"code\":\"Shop\",\"label\":\"A\",\"enabled\":true},{\"code\":\"SHOP\",\"label\":\"B\",\"enabled\":true}]");
    [Fact, Trait("CaseId", "RETAILER-TYPE-PARSE-04"), Trait("Classification", "A")]
    public void Duplicate_labels_are_rejected_after_trimming_and_case_folding()
        => Invalid("[{\"code\":\"A\",\"label\":\"Shop\",\"enabled\":true},{\"code\":\"B\",\"label\":\" shop \",\"enabled\":true}]");
    [Fact, Trait("CaseId", "RETAILER-TYPE-PARSE-05"), Trait("Classification", "A")]
    public void Configuration_with_every_option_disabled_is_rejected()
        => Invalid("[{\"code\":\"A\",\"label\":\"Shop\",\"enabled\":false}]");
    [Fact, Trait("CaseId", "RETAILER-TYPE-PARSE-06"), Trait("Classification", "A")]
    public void Enabled_requires_a_JSON_boolean_rather_than_a_string()
        => Invalid("[{\"code\":\"A\",\"label\":\"Shop\",\"enabled\":\"true\"}]");
    [Fact, Trait("CaseId", "RETAILER-TYPE-PARSE-07"), Trait("Classification", "B")]
    public void Empty_option_array_is_rejected() => Invalid("[]");
    [Fact, Trait("CaseId", "RETAILER-TYPE-PARSE-08"), Trait("Classification", "B")]
    public void Exactly_50_distinct_options_are_preserved()
    {
        var rows = Enumerable.Range(0, 50).Select(i => new RetailerModelOption($"Model{i}", $"Model {i}", true)).ToArray();
        var result = Parse(JsonSerializer.Serialize(rows, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        Assert.Equal(rows, result); Assert.Equal(50, result.Count); Assert.Equal("Model0", result[0].Code); Assert.Equal("Model49", result[49].Code);
    }
    [Fact, Trait("CaseId", "RETAILER-TYPE-PARSE-09"), Trait("Classification", "B")]
    public void A_51st_option_is_rejected_before_individual_row_processing()
        => Invalid(JsonSerializer.Serialize(Enumerable.Range(0, 51).Select(i => new { code = $"Model{i}", label = $"Model {i}", enabled = true })));
    [Fact, Trait("CaseId", "RETAILER-TYPE-PARSE-10"), Trait("Classification", "B")]
    public void Code_one_character_over_30_is_rejected()
        => Invalid(JsonSerializer.Serialize(new[] { new { code = new string('A', 31), label = "Shop", enabled = true } }));
}
