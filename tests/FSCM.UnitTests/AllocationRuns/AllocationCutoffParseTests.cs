using System.Text.Json;
using FSCM.Application.Features.AllocationRuns;
using FSCM.Application.Features.WarehouseConfiguration;

namespace FSCM.UnitTests.AllocationRuns;

[Trait("ProductionMethod", "PurchaseOrderCutoffs.Parse(JsonElement value)")]
public sealed class AllocationCutoffParseTests
{
    [Fact, Trait("CaseId", "CUT-PARSE-01"), Trait("Classification", "N")]
    public void Published_slots_are_returned_in_their_original_order()
    {
        using var json = JsonDocument.Parse("[\"08:30\",\"12:15\",\"18:45\"]");
        Assert.Equal(["08:30", "12:15", "18:45"], PurchaseOrderCutoffs.Parse(json.RootElement));
        Assert.Equal(3, json.RootElement.GetArrayLength());
    }

    [Theory, Trait("Classification", "A")]
    [InlineData("CUT-PARSE-02", "{\"slots\":[\"09:00\"]}")]
    public void A_non_array_configuration_is_rejected(string caseId, string value) => Reject(caseId, value);

    [Theory, Trait("Classification", "A")]
    [InlineData("CUT-PARSE-03", "[\"8:30\"]")]
    public void A_time_without_two_digit_hours_is_rejected(string caseId, string value) => Reject(caseId, value);

    [Theory, Trait("Classification", "A")]
    [InlineData("CUT-PARSE-04", "[\"09:00\",\"09:00\"]")]
    public void Duplicate_slots_are_rejected(string caseId, string value) => Reject(caseId, value);

    [Theory, Trait("Classification", "A")]
    [InlineData("CUT-PARSE-05", "[\"13:00\",\"09:00\"]")]
    public void Descending_slots_are_rejected(string caseId, string value) => Reject(caseId, value);

    [Theory, Trait("Classification", "A")]
    [InlineData("CUT-PARSE-06", "[\"09:00\",null]")]
    public void A_non_string_array_item_is_rejected(string caseId, string value) => Reject(caseId, value);

    [Fact, Trait("CaseId", "CUT-PARSE-07"), Trait("Classification", "B")]
    public void An_empty_array_is_below_the_minimum_slot_count() => Reject("CUT-PARSE-07", "[]");

    [Fact, Trait("CaseId", "CUT-PARSE-08"), Trait("Classification", "B")]
    public void One_slot_at_midnight_is_accepted()
    {
        using var json = JsonDocument.Parse("[\"00:00\"]");
        Assert.Equal(["00:00"], PurchaseOrderCutoffs.Parse(json.RootElement));
    }

    [Fact, Trait("CaseId", "CUT-PARSE-09"), Trait("Classification", "B")]
    public void Exactly_twenty_four_distinct_slots_are_accepted()
    {
        string[] slots = ["00:00", "01:00", "02:00", "03:00", "04:00", "05:00", "06:00", "07:00",
            "08:00", "09:00", "10:00", "11:00", "12:00", "13:00", "14:00", "15:00",
            "16:00", "17:00", "18:00", "19:00", "20:00", "21:00", "22:00", "23:00"];
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(slots));
        Assert.Equal(slots, PurchaseOrderCutoffs.Parse(json.RootElement));
    }

    [Fact, Trait("CaseId", "CUT-PARSE-10"), Trait("Classification", "B")]
    public void Twenty_five_otherwise_valid_slots_exceed_the_maximum()
    {
        // Distinct, ordered and parseable: only the array length is invalid.
        string[] slots = ["00:00", "00:01", "00:02", "00:03", "00:04", "00:05", "00:06", "00:07",
            "00:08", "00:09", "00:10", "00:11", "00:12", "00:13", "00:14", "00:15",
            "00:16", "00:17", "00:18", "00:19", "00:20", "00:21", "00:22", "00:23", "00:24"];
        Reject("CUT-PARSE-10", JsonSerializer.Serialize(slots));
    }

    private static void Reject(string caseId, string value)
    {
        Assert.StartsWith("CUT-PARSE-", caseId);
        using var json = JsonDocument.Parse(value);
        var error = Assert.Throws<WarehouseConfigurationOperationException>(() => PurchaseOrderCutoffs.Parse(json.RootElement));
        Assert.Equal("validation_error", error.Code);
    }
}
