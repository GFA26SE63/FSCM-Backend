using FSCM.Application.Features.Complaints;

namespace FSCM.UnitTests.Complaints;

[Trait("ProductionMethod", "PodClaimOrigin.Read(string? json)")]
public sealed class PodClaimOriginTests
{
    private static readonly Guid Root = Guid.Parse("df400000-0000-0000-0000-000000000001");
    private static readonly Guid Shipment = Guid.Parse("df400000-0000-0000-0000-000000000002");
    private static readonly Guid Receipt = Guid.Parse("df400000-0000-0000-0000-000000000003");
    private static string Json(string root = "df400000-0000-0000-0000-000000000001",
        string shipment = "df400000-0000-0000-0000-000000000002",
        string receipt = "df400000-0000-0000-0000-000000000003", string custody = "\"Driver\"") =>
        $"{{\"RootSalesOrderId\":\"{root}\",\"ShipmentId\":\"{shipment}\",\"ReceiptId\":\"{receipt}\",\"GoodsCustody\":{custody}}}";

    private static void Invalid(string? json)
    {
        var error = Assert.Throws<ComplaintOperationException>(() => PodClaimOrigin.Read(json));
        Assert.Equal("conflict", error.Code);
        Assert.Equal("Nguồn hồ sơ POD không hợp lệ; cần đối soát trước khi xử lý.", error.Message);
    }

    [Fact, Trait("CaseId", "POD-ORIGIN-01"), Trait("Classification", "N")]
    public void Driver_custody_preserves_the_three_document_identifiers() =>
        Assert.Equal(new PodClaimOrigin(Root, Shipment, Receipt, "Driver"), PodClaimOrigin.Read(Json()));

    [Fact, Trait("CaseId", "POD-ORIGIN-02"), Trait("Classification", "N")]
    public void Retailer_custody_is_a_supported_origin() =>
        Assert.Equal(new PodClaimOrigin(Root, Shipment, Receipt, "Retailer"),
            PodClaimOrigin.Read(Json(custody: "\"Retailer\"")));

    [Fact, Trait("CaseId", "POD-ORIGIN-03"), Trait("Classification", "N")]
    public void Legacy_origin_without_a_custody_field_keeps_null_custody() =>
        Assert.Equal(new PodClaimOrigin(Root, Shipment, Receipt, null), PodClaimOrigin.Read(
            "{\"RootSalesOrderId\":\"df400000-0000-0000-0000-000000000001\",\"ShipmentId\":\"df400000-0000-0000-0000-000000000002\",\"ReceiptId\":\"df400000-0000-0000-0000-000000000003\"}"));

    [Fact, Trait("CaseId", "POD-ORIGIN-04"), Trait("Classification", "A")]
    public void Malformed_JSON_becomes_a_reconciliation_conflict() => Invalid("{");

    [Fact, Trait("CaseId", "POD-ORIGIN-05"), Trait("Classification", "A")]
    public void Empty_root_order_identifier_is_rejected() =>
        Invalid(Json(root: "00000000-0000-0000-0000-000000000000"));

    [Fact, Trait("CaseId", "POD-ORIGIN-06"), Trait("Classification", "A")]
    public void Empty_shipment_identifier_is_rejected() =>
        Invalid(Json(shipment: "00000000-0000-0000-0000-000000000000"));

    [Fact, Trait("CaseId", "POD-ORIGIN-07"), Trait("Classification", "A")]
    public void Empty_receipt_identifier_is_rejected() =>
        Invalid(Json(receipt: "00000000-0000-0000-0000-000000000000"));

    [Fact, Trait("CaseId", "POD-ORIGIN-08"), Trait("Classification", "A")]
    public void Warehouse_custody_is_not_accepted_as_a_POD_origin() => Invalid(Json(custody: "\"Warehouse\""));

    [Fact, Trait("CaseId", "POD-ORIGIN-09"), Trait("Classification", "B")]
    public void Missing_origin_is_not_treated_as_an_optional_snapshot() => Invalid(null);

    [Fact, Trait("CaseId", "POD-ORIGIN-10"), Trait("Classification", "B")]
    public void Empty_object_is_rejected_instead_of_creating_an_all_default_origin() => Invalid("{}");
}
