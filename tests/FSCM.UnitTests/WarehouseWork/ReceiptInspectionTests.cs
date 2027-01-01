using System.Text.Json;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.WarehouseWork;

// Replaces the four pure-domain workflow facts formerly placed in the integration
// project. Actual receipt/stock/ACK/transaction tests remain integration tests.
// Normalize output is observed with JsonDocument, never with ReceiptInspection.Read.
[Trait("ProductionMethod", "ReceiptInspection.Normalize(IEnumerable<string> expectedCodes, ReceiptCartonInspection[] rows)")]
public sealed class ReceiptInspectionNormalizationTests
{
    [Fact, Trait("CaseId", "INSPECT-NORMALIZE-01"), Trait("Classification", "N")]
    public void Accepted_cartons_are_sorted_by_ordinal_CID_and_lose_irrelevant_annotations()
    {
        ReceiptCartonInspection[] input = [new("CID-B", "Accepted", "Unused", "Q-1"), new("CID-A", "Accepted", null, null)];
        var before = input.ToArray();
        var json = ReceiptInspection.Normalize(["CID-B", "CID-A"], input);
        InspectionJson.AssertRows(json, new ReceiptCartonInspection("CID-A", "Accepted", null, null), new("CID-B", "Accepted", null, null));
        Assert.Equal(before, input);
    }

    [Fact, Trait("CaseId", "INSPECT-NORMALIZE-02"), Trait("Classification", "N")]
    public void Damaged_cartons_preserve_the_disposition_and_trim_reason_and_quarantine_location()
    {
        ReceiptCartonInspection[] input = [new("CID-A", "Damaged", "  Vỏ hộp hỏng  ", "  Q-01  ")];
        var json = ReceiptInspection.Normalize(["CID-A"], input);
        InspectionJson.AssertRows(json, new ReceiptCartonInspection("CID-A", "Damaged", "Vỏ hộp hỏng", "Q-01"));
        Assert.Equal("  Vỏ hộp hỏng  ", input[0].Reason); Assert.Equal("  Q-01  ", input[0].QuarantineLocation);
    }

    [Fact, Trait("CaseId", "INSPECT-NORMALIZE-03"), Trait("Classification", "N")]
    public void Missing_cartons_keep_their_reason_but_do_not_claim_a_quarantine_location()
    {
        ReceiptCartonInspection[] input = [new("CID-A", "Missing", "  Không về kho  ", "Q-UNUSED")];
        var json = ReceiptInspection.Normalize(["CID-A"], input);
        InspectionJson.AssertRows(json, new ReceiptCartonInspection("CID-A", "Missing", "Không về kho", null));
        Assert.Equal("Q-UNUSED", input[0].QuarantineLocation);
    }

    [Fact, Trait("CaseId", "INSPECT-NORMALIZE-04"), Trait("Classification", "A")]
    public void A_duplicate_CID_cannot_stand_in_for_a_different_manifest_carton() =>
        InspectionJson.Rejected(["CID-A", "CID-B"], [new("CID-A", "Accepted", null, null), new("CID-A", "Accepted", null, null)],
            "Phải kiểm đếm đúng mỗi CID trong pallet một lần.");

    [Fact, Trait("CaseId", "INSPECT-NORMALIZE-05"), Trait("Classification", "A")]
    public void A_foreign_CID_is_rejected_even_if_the_row_count_matches() =>
        InspectionJson.Rejected(["CID-A"], [new("CID-X", "Accepted", null, null)],
            "Phải kiểm đếm đúng mỗi CID trong pallet một lần.");

    [Fact, Trait("CaseId", "INSPECT-NORMALIZE-06"), Trait("Classification", "A")]
    public void An_unknown_disposition_is_rejected() =>
        InspectionJson.Rejected(["CID-A"], [new("CID-A", "Rejected", "Lý do", null)], "Kết quả kiểm đếm không hợp lệ.");

    [Fact, Trait("CaseId", "INSPECT-NORMALIZE-07"), Trait("Classification", "A")]
    public void A_missing_carton_requires_a_nonblank_reason() =>
        InspectionJson.Rejected(["CID-A"], [new("CID-A", "Missing", " ", null)], InspectionJson.ReasonError);

    [Fact, Trait("CaseId", "INSPECT-NORMALIZE-08"), Trait("Classification", "A")]
    public void A_damaged_carton_requires_a_nonblank_quarantine_location() =>
        InspectionJson.Rejected(["CID-A"], [new("CID-A", "Damaged", "Hỏng", " ")], InspectionJson.ReasonError);

    [Fact, Trait("CaseId", "INSPECT-NORMALIZE-09"), Trait("Classification", "B")]
    public void One_row_fewer_than_the_manifest_is_incomplete() =>
        InspectionJson.Rejected(["CID-A", "CID-B"], [new("CID-A", "Accepted", null, null)],
            "Phải kiểm đếm đúng mỗi CID trong pallet một lần.");

    [Fact, Trait("CaseId", "INSPECT-NORMALIZE-10"), Trait("Classification", "B")]
    public void A_reason_at_the_300_character_limit_is_preserved()
    {
        var reason = new string('L', 300);
        var json = ReceiptInspection.Normalize(["CID-A"], [new("CID-A", "Missing", reason, null)]);
        InspectionJson.AssertRows(json, new ReceiptCartonInspection("CID-A", "Missing", reason, null));
    }
}

[Trait("ProductionMethod", "ReceiptInspection.Read(string json)")]
[Trait("ReviewStatus", "Partial: five distinct deserialization/null/cardinality cases; no independent ten-case inspection policy in this reader")]
public sealed class ReceiptInspectionReadTests
{
    [Fact, Trait("CaseId", "INSPECT-READ-01"), Trait("Classification", "N")]
    public void Reading_preserves_stored_order_dispositions_and_exact_annotation_text()
    {
        const string json = "[{\"CartonCode\":\"CID-B\",\"Disposition\":\"Missing\",\"Reason\":\" Short \",\"QuarantineLocation\":null}," +
            "{\"CartonCode\":\"CID-A\",\"Disposition\":\"Damaged\",\"Reason\":\"Wet\",\"QuarantineLocation\":\"Q-02\"}]";
        var result = ReceiptInspection.Read(json);
        Assert.Equal(new[] { new ReceiptCartonInspection("CID-B", "Missing", " Short ", null),
            new ReceiptCartonInspection("CID-A", "Damaged", "Wet", "Q-02") }, result);
    }

    [Fact, Trait("CaseId", "INSPECT-READ-02"), Trait("Classification", "A")]
    public void Malformed_JSON_is_not_silently_returned_as_empty_inspection() =>
        Assert.ThrowsAny<JsonException>(() => ReceiptInspection.Read("[{"));

    [Fact, Trait("CaseId", "INSPECT-READ-03"), Trait("Classification", "A")]
    public void An_object_root_cannot_replace_the_inspection_array() =>
        Assert.ThrowsAny<JsonException>(() => ReceiptInspection.Read("{}"));

    [Fact, Trait("CaseId", "INSPECT-READ-04"), Trait("Classification", "B")]
    public void A_null_root_is_missing_inspection_data()
    {
        var error = Assert.Throws<ArgumentException>(() => ReceiptInspection.Read("null"));
        Assert.Equal("Thiếu kết quả kiểm đếm.", error.Message);
    }

    [Fact, Trait("CaseId", "INSPECT-READ-05"), Trait("Classification", "B")]
    public void An_explicit_empty_array_remains_an_empty_inspection() => Assert.Empty(ReceiptInspection.Read("[]"));
}

internal static class InspectionJson
{
    internal const string ReasonError = "Hàng thiếu/hỏng cần lý do (tối đa 300 ký tự); hàng hỏng cần vị trí cách ly (tối đa 100 ký tự).";
    internal static void AssertRows(string json, params ReceiptCartonInspection[] expected)
    {
        using var document = JsonDocument.Parse(json);
        Assert.Equal(JsonValueKind.Array, document.RootElement.ValueKind);
        Assert.Equal(expected.Length, document.RootElement.GetArrayLength());
        for (var index = 0; index < expected.Length; index++)
        {
            var row = document.RootElement[index];
            Assert.Equal(expected[index].CartonCode, row.GetProperty("CartonCode").GetString());
            Assert.Equal(expected[index].Disposition, row.GetProperty("Disposition").GetString());
            Assert.Equal(expected[index].Reason, row.GetProperty("Reason").GetString());
            Assert.Equal(expected[index].QuarantineLocation, row.GetProperty("QuarantineLocation").GetString());
        }
    }
    internal static void Rejected(string[] expected, ReceiptCartonInspection[] rows, string message)
    {
        var before = rows.ToArray(); var codesBefore = expected.ToArray();
        var error = Assert.Throws<ArgumentException>(() => ReceiptInspection.Normalize(expected, rows));
        Assert.Equal(message, error.Message); Assert.Equal(before, rows); Assert.Equal(codesBefore, expected);
    }
}
