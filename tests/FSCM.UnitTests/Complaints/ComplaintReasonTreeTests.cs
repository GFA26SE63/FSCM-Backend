using System.Text.Json;
using FSCM.Application.Features.Complaints;

namespace FSCM.UnitTests.Complaints;

public sealed class ComplaintReasonTreeTests
{
    private static readonly ComplaintReason Damaged = new("box", "Vỡ thùng", "Complaint", "Damaged", true,
        [new("Replacement", "Đổi thùng"), new("DebtOffset", "Cấn trừ")]);
    private static readonly ComplaintReason Shortage = new("short", "Giao thiếu", "Complaint", "Shortage", true,
        [new("CashRefund", "Hoàn tiền")]);
    private static readonly ComplaintReasonTree Tree = new(3, [Damaged, Shortage]);
    private static readonly CreateComplaintData Request = new("SO", "SKU", "QR", 0, null, null,
        IssueType: "Damaged", ReasonCode: "box", RequestedHandling: "Replacement", ReasonVersion: 3);

    [Fact]
    public void Selects_the_configured_child_independently_of_the_financial_settlement()
    {
        var (reason, handling) = Tree.Select(Request);
        Assert.Equal("Vỡ thùng", reason.Name);
        Assert.Equal("Đổi thùng", handling.Name);
        Assert.Equal("Cấn trừ", Tree.Select(Request with { RequestedHandling = "DebtOffset" }).Handling.Name);
    }

    [Fact]
    public void Inactive_reasons_are_hidden_and_unselectable()
    {
        var tree = Tree with { Reasons = [Damaged with { IsActive = false }, Shortage] };
        Assert.Equal(Shortage, Assert.Single(tree.Active().Reasons));
        Assert.Throws<ComplaintOperationException>(() => tree.Select(Request));
    }

    [Fact]
    public void Rejects_wrong_branch_payment_issue_type_or_incomplete_input()
    {
        foreach (var invalid in new[]
        {
            Request with { RequestType = "Return" }, Request with { IssueType = "Shortage" },
            Request with { ReasonCode = "unknown" }, Request with { ReasonCode = null },
            Request with { RequestedHandling = null }, Request with { ReasonVersion = null },
            Request with { RequestedHandling = "CashRefund", SettlementMethod = "CashRefund" },
            Request with { RequestedHandling = "DebtOffset", SettlementMethod = "CashRefund" },
        })
            Assert.Equal("validation_error", Assert.Throws<ComplaintOperationException>(() => Tree.Select(invalid)).Code);
    }

    [Fact]
    public void Stale_selection_must_be_reloaded_even_when_codes_still_match()
    {
        var error = Assert.Throws<ComplaintOperationException>(() => Tree.Select(Request with { ReasonVersion = 2 }));
        Assert.Equal("complaint_reasons_changed", error.Code);
    }

    [Fact]
    public void Old_mobile_requests_keep_their_hash_and_cannot_bypass_a_changed_catalog()
    {
        var legacy = new CreateComplaintData("SO", "SKU", "QR", 0, null, null);
        Assert.DoesNotContain("Reason", JsonSerializer.Serialize(legacy));
        Assert.DoesNotContain("RequestedHandling", JsonSerializer.Serialize(legacy));
        var defaults = ComplaintReasonTree.Defaults();
        Assert.Equal("Shortage", defaults.Select(legacy).Reason.Code);
        Assert.Equal("DebtOffset", defaults.Select(legacy).Handling.Code);
        Assert.Equal("Return", defaults.Select(legacy with { RequestType = "Return", IssueType = "Damaged" }).Reason.IssueType);
        Assert.Throws<ComplaintOperationException>(() => Tree.Select(legacy));
    }

    [Fact]
    public void Invalid_trees_are_rejected_before_publishing()
    {
        foreach (ComplaintReason[] reasons in new ComplaintReason[][]
        {
            [], [Damaged, Shortage with { Code = "BOX" }], [Damaged, Shortage with { Name = " vỡ thùng " }],
            [Damaged with { Code = "bad code" }], [Damaged with { Name = " " }],
            [Damaged with { RequestType = "Return" }], [Shortage with { RequestType = "DamagedCollection" }],
            [Damaged with { IssueType = "Other" }], [Damaged with { Options = [] }],
            [Damaged with { Options = [new("None", "Không")] }],
            [Damaged with { Options = [new("CashRefund", "Hoàn"), new("CashRefund", "Trả")] }],
            [Damaged with { Options = [new("CashRefund", "Hoàn"), new("DebtOffset", "hoàn")] }],
            [null!], [Damaged with { Options = [null!] }]
        })
            Assert.Throws<ComplaintOperationException>(() => new ComplaintReasonTree(3, reasons).Normalize());
    }
}
