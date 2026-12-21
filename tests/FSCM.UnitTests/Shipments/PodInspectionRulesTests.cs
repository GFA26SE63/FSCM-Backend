using FSCM.Application.Features.Shipments;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.Shipments;

public sealed class PodInspectionRulesTests
{
    private static readonly Guid Batch = Guid.NewGuid();
    private static readonly Guid OtherBatch = Guid.NewGuid();
    private static readonly Guid Line = Guid.NewGuid();
    private static ShipmentLabelView Label(string code, Guid batch) => new(new BatchQrLabel { QrCode = code, Quantity = 1 }, batch);
    private static readonly ShipmentLabelView[] Labels = [Label("CID-A", Batch), Label("CID-B", Batch), Label("CID-C", OtherBatch)];

    [Fact]
    public void Missing_goods_need_no_fake_scan_or_photo_and_damage_is_checked_separately_by_batch()
    {
        PodInspectionRules.Validate(new([], null, "Giao thiếu"), [new(Line, Batch, 0, 0)], Labels,
            new HashSet<string>(), true, 0);
        PodInspectionRules.Validate(new(["CID-A"], "Driver", "Hỏng"),
            [new(Line, Batch, 2, 1), new(Line, OtherBatch, 1, 0)], Labels,
            new HashSet<string> { "CID-A", "CID-B", "CID-C" }, true, 1);
    }

    [Theory]
    [InlineData("wrong-cid")]
    [InlineData("duplicate-cid")]
    [InlineData("wrong-batch")]
    [InlineData("no-custody")]
    [InlineData("no-photo")]
    [InlineData("no-reason")]
    [InlineData("unscanned-quantity")]
    public void Rejects_inconsistent_evidence_custody_and_quantities(string error)
    {
        string[] codes = error == "wrong-cid" ? ["CID-X"] : error == "duplicate-cid" ? ["CID-A", "CID-A"] : ["CID-A"];
        ConfirmShipmentReceiptLineData[] lines = [new(Line, Batch, error == "unscanned-quantity" ? 1 : 2, error == "wrong-batch" ? 0 : 1),
            new(Line, OtherBatch, 1, error == "wrong-batch" ? 1 : 0)];
        Assert.Throws<ShipmentOperationException>(() => PodInspectionRules.Validate(
            new(codes, error == "no-custody" ? null : "Retailer", error == "no-reason" ? "" : "Hỏng"),
            lines, Labels, new HashSet<string> { "CID-A", "CID-B", "CID-C" }, true, error == "no-photo" ? 0 : 1));
    }
}
