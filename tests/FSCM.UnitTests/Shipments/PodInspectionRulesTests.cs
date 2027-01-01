using System.Text.Json;
using FSCM.Application.Features.Shipments;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.Shipments;

[Trait("ProductionMethod", "PodInspectionRules.Validate(PodInspectionData inspection, IReadOnlyCollection<ConfirmShipmentReceiptLineData> lines, IReadOnlyCollection<ShipmentLabelView> labels, ISet<string> scanned, bool hasException, int photoCount)")]
public sealed class PodInspectionRulesTests
{
    private static readonly Guid Batch = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid OtherBatch = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Line = Guid.Parse("33333333-3333-3333-3333-333333333333");

    // Ten scenarios keep receipt, custody, evidence and batch-quantity decisions separate.
    [Fact, Trait("CaseId", "POD-01"), Trait("Classification", "N")]
    public void Missing_goods_need_a_reason_but_no_damage_scan_custody_or_photo() =>
        Accept(new([], null, "Missing cartons"), [new(Line, Batch, 0, 0)], Labels(), new HashSet<string>(), 0);

    [Fact, Trait("CaseId", "POD-02"), Trait("Classification", "N")]
    public void Driver_custody_accepts_trimmed_case_insensitive_damage_codes() =>
        Accept(new([" cid-a "], "Driver", "Damaged carton"), Lines(), Labels(), Scanned(), 1);

    [Fact, Trait("CaseId", "POD-03"), Trait("Classification", "N")]
    public void Retailer_custody_accepts_matching_damage_for_each_batch() =>
        Accept(new(["CID-A", "CID-C"], "Retailer", "Damaged cartons"),
            [new(Line, Batch, 2, 1), new(Line, OtherBatch, 1, 1)], Labels(), Scanned(), 2);

    [Fact, Trait("CaseId", "POD-04"), Trait("Classification", "A")]
    public void An_exception_cannot_use_a_whitespace_reason() =>
        Reject(new(["CID-A"], "Driver", " \t"), Lines(), Labels(), Scanned(), 1);

    [Fact, Trait("CaseId", "POD-05"), Trait("Classification", "A")]
    public void A_damage_code_not_in_the_scanned_set_is_rejected() =>
        Reject(new(["CID-A"], "Driver", "Damaged"), Lines(), Labels(), new HashSet<string> { "CID-B", "CID-C" }, 1);

    [Fact, Trait("CaseId", "POD-07"), Trait("Classification", "A")]
    public void Damage_codes_cannot_duplicate_after_normalization() =>
        Reject(new(["CID-A", " cid-a "], "Driver", "Damaged"), Lines(), Labels(), Scanned(), 1);

    [Fact, Trait("CaseId", "POD-08"), Trait("Classification", "A")]
    public void Damage_cannot_be_assigned_to_another_batch_even_when_the_total_matches() =>
        Reject(new(["CID-A"], "Driver", "Damaged"),
            [new(Line, Batch, 2, 0), new(Line, OtherBatch, 1, 1)], Labels(), Scanned(), 1);

    [Fact, Trait("CaseId", "POD-09"), Trait("Classification", "A")]
    public void Damaged_goods_require_a_supported_custody_selection() =>
        Reject(new(["CID-A"], null, "Damaged"), Lines(), Labels(), Scanned(), 1);

    [Fact, Trait("CaseId", "POD-10"), Trait("Classification", "B")]
    public void Zero_photos_is_below_the_minimum_for_damaged_goods() =>
        Reject(new(["CID-A"], "Retailer", "Damaged"), Lines(), Labels(), Scanned(), 0);

    [Fact, Trait("CaseId", "POD-11"), Trait("Classification", "A")]
    public void Received_quantity_must_match_the_scanned_cartons_in_each_batch() =>
        Reject(new(["CID-A"], "Retailer", "Damaged"),
            [new(Line, Batch, 1, 1), new(Line, OtherBatch, 1, 0)], Labels(), Scanned(), 1);

    private static ShipmentLabelView[] Labels() =>
    [
        new(new BatchQrLabel { QrCode = "CID-A", Quantity = 1 }, Batch),
        new(new BatchQrLabel { QrCode = "CID-B", Quantity = 1 }, Batch),
        new(new BatchQrLabel { QrCode = "CID-C", Quantity = 1 }, OtherBatch)
    ];
    private static ConfirmShipmentReceiptLineData[] Lines() => [new(Line, Batch, 2, 1), new(Line, OtherBatch, 1, 0)];
    private static HashSet<string> Scanned() => ["CID-A", "CID-B", "CID-C"];

    private static void Accept(PodInspectionData inspection, ConfirmShipmentReceiptLineData[] lines,
        ShipmentLabelView[] labels, HashSet<string> scanned, int photos)
    {
        var before = JsonSerializer.Serialize(new { inspection, lines, labels, scanned });
        PodInspectionRules.Validate(inspection, lines, labels, scanned, true, photos);
        Assert.Equal(before, JsonSerializer.Serialize(new { inspection, lines, labels, scanned }));
    }

    private static void Reject(PodInspectionData inspection, ConfirmShipmentReceiptLineData[] lines,
        ShipmentLabelView[] labels, HashSet<string> scanned, int photos)
    {
        var before = JsonSerializer.Serialize(new { inspection, lines, labels, scanned });
        var error = Assert.Throws<ShipmentOperationException>(() =>
            PodInspectionRules.Validate(inspection, lines, labels, scanned, true, photos));
        Assert.Equal("validation_error", error.Code);
        Assert.Equal(before, JsonSerializer.Serialize(new { inspection, lines, labels, scanned }));
    }
}
