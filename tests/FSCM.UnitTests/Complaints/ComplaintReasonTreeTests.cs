using FSCM.Application.Features.Complaints;
namespace FSCM.UnitTests.Complaints;

internal static class ReasonTreeFixture
{
    internal static ComplaintReason Damaged => new("box", "Vỡ thùng", "Complaint", "Damaged", true,
        [new("Replacement", "Đổi thùng"), new("DebtOffset", "Cấn trừ")]);
    internal static ComplaintReasonTree Tree => new(3, [Damaged]);
    internal static CreateComplaintData Request => new("SO", "SKU", "QR", 0, null, null,
        IssueType: "Damaged", ReasonCode: "box", RequestedHandling: "Replacement", ReasonVersion: 3);
    internal static void Invalid(Action action, string message)
    {
        var error = Assert.Throws<ComplaintOperationException>(action);
        Assert.Equal("validation_error", error.Code); Assert.Equal(message, error.Message);
    }
}

[Trait("ProductionMethod", "ComplaintReasonTree.Normalize()")]
public sealed class ComplaintReasonNormalizationTests
{
    [Fact, Trait("CaseId", "REASON-NORMALIZE-01"), Trait("Classification", "N")]
    public void Trims_names_without_mutating_input_or_changing_version()
    {
        var original = ReasonTreeFixture.Damaged with { Name = "  Vỡ thùng  ", Options = [new("Replacement", "  Đổi thùng  ")] };
        var tree = new ComplaintReasonTree(3, [original]); var result = tree.Normalize();
        Assert.Equal(3, result.Version); var reason = Assert.Single(result.Reasons);
        Assert.Equal("box", reason.Code); Assert.Equal("Vỡ thùng", reason.Name); Assert.Equal("Complaint", reason.RequestType); Assert.Equal("Damaged", reason.IssueType); Assert.True(reason.IsActive);
        Assert.Equal(new ComplaintHandlingOption("Replacement", "Đổi thùng"), Assert.Single(result.Reasons[0].Options));
        Assert.Equal("  Vỡ thùng  ", original.Name); Assert.Equal("  Đổi thùng  ", original.Options[0].Name); Assert.NotSame(tree, result);
    }
    [Fact, Trait("CaseId", "REASON-NORMALIZE-02"), Trait("Classification", "N")]
    public void Allows_equal_names_in_different_request_types_and_preserves_disabled_entries()
    {
        var result = new ComplaintReasonTree(3, [ReasonTreeFixture.Damaged,
            ReasonTreeFixture.Damaged with { Code = "return", RequestType = "Return", IssueType = "Return", IsActive = false }]).Normalize();
        Assert.Equal(new[] { "box", "return" }, result.Reasons.Select(x => x.Code));
        Assert.Equal(new[] { "Vỡ thùng", "Vỡ thùng" }, result.Reasons.Select(x => x.Name));
        Assert.Equal(new[] { true, false }, result.Reasons.Select(x => x.IsActive));
    }
    [Fact, Trait("CaseId", "REASON-NORMALIZE-03"), Trait("Classification", "A")]
    public void Rejects_reason_codes_that_differ_only_in_case()
        => ReasonTreeFixture.Invalid(() => new ComplaintReasonTree(3, [ReasonTreeFixture.Damaged, ReasonTreeFixture.Damaged with { Code = "BOX", Name = "Other" }]).Normalize(), "Mã lý do không hợp lệ hoặc bị trùng.");
    [Fact, Trait("CaseId", "REASON-NORMALIZE-04"), Trait("Classification", "A")]
    public void Rejects_duplicate_trimmed_names_within_the_same_request_type()
        => ReasonTreeFixture.Invalid(() => new ComplaintReasonTree(3, [ReasonTreeFixture.Damaged, ReasonTreeFixture.Damaged with { Code = "other", Name = " vỡ thùng " }]).Normalize(), "Tên lý do phải có 1–150 ký tự và không trùng trong cùng loại yêu cầu.");
    [Fact, Trait("CaseId", "REASON-NORMALIZE-05"), Trait("Classification", "A")]
    public void Rejects_an_issue_outside_the_request_branch()
        => ReasonTreeFixture.Invalid(() => new ComplaintReasonTree(3, [ReasonTreeFixture.Damaged with { RequestType = "Return" }]).Normalize(), "Nhóm lý do không phù hợp với loại yêu cầu.");
    [Fact, Trait("CaseId", "REASON-NORMALIZE-06"), Trait("Classification", "A")]
    public void Rejects_an_unknown_handling_code()
        => ReasonTreeFixture.Invalid(() => new ComplaintReasonTree(3, [ReasonTreeFixture.Damaged with { Options = [new("None", "Ignore")] }]).Normalize(), "Mỗi lý do cần có hình thức xử lý hợp lệ với tên từ 1–150 ký tự.");
    [Fact, Trait("CaseId", "REASON-NORMALIZE-07"), Trait("Classification", "A")]
    public void Rejects_duplicate_handling_labels_after_trimming_and_case_folding()
        => ReasonTreeFixture.Invalid(() => new ComplaintReasonTree(3, [ReasonTreeFixture.Damaged with { Options = [new("Replacement", "Gift"), new("DebtOffset", " gift ")] }]).Normalize(), "Mã và tên hình thức xử lý không được trùng trong cùng lý do.");
    [Fact, Trait("CaseId", "REASON-NORMALIZE-08"), Trait("Classification", "B")]
    public void Rejects_an_empty_reason_collection()
        => ReasonTreeFixture.Invalid(() => new ComplaintReasonTree(3, []).Normalize(), "Cần ít nhất một lý do hợp lệ.");
    [Fact, Trait("CaseId", "REASON-NORMALIZE-09"), Trait("Classification", "B")]
    public void Accepts_the_maximum_reason_code_length()
    {
        var input = ReasonTreeFixture.Damaged with { Code = new string('a', 64) };
        var result = Assert.Single(new ComplaintReasonTree(3, [input]).Normalize().Reasons);
        Assert.Equal(new string('a', 64), result.Code); Assert.Equal("Vỡ thùng", result.Name); Assert.Equal(input.Options, result.Options);
    }
    [Fact, Trait("CaseId", "REASON-NORMALIZE-10"), Trait("Classification", "B")]
    public void Rejects_a_reason_code_one_character_over_the_limit()
        => ReasonTreeFixture.Invalid(() => new ComplaintReasonTree(3, [ReasonTreeFixture.Damaged with { Code = new string('a', 65) }]).Normalize(), "Mã lý do không hợp lệ hoặc bị trùng.");
}

[Trait("ProductionMethod", "ComplaintReasonTree.Select(CreateComplaintData data)")]
public sealed class ComplaintReasonSelectionTests
{
    private static void Selected((ComplaintReason Reason, ComplaintHandlingOption Handling) result, ComplaintReason expected, string code, string name)
    { Assert.Same(expected, result.Reason); Assert.Equal(new ComplaintHandlingOption(code, name), result.Handling); }
    [Fact, Trait("CaseId", "REASON-SELECT-01"), Trait("Classification", "N")]
    public void Replacement_preference_is_independent_of_financial_settlement()
    { var tree = ReasonTreeFixture.Tree; Selected(tree.Select(ReasonTreeFixture.Request), tree.Reasons[0], "Replacement", "Đổi thùng"); }
    [Fact, Trait("CaseId", "REASON-SELECT-02"), Trait("Classification", "N")]
    public void Financial_preference_matching_settlement_is_selected()
    { var tree = ReasonTreeFixture.Tree; Selected(tree.Select(ReasonTreeFixture.Request with { RequestedHandling = "DebtOffset" }), tree.Reasons[0], "DebtOffset", "Cấn trừ"); }
    [Fact, Trait("CaseId", "REASON-SELECT-03"), Trait("Classification", "N")]
    public void Legacy_complaint_without_issue_uses_the_shortage_branch()
    {
        var reason = new ComplaintReason("Shortage", "Missing", "Complaint", "Shortage", true, [new("DebtOffset", "Offset")]);
        var tree = new ComplaintReasonTree(3, [reason]);
        Selected(tree.Select(new("SO", "SKU", "QR", 0, null, null)), reason, "DebtOffset", "Offset");
    }
    [Fact, Trait("CaseId", "REASON-SELECT-04"), Trait("Classification", "N")]
    public void Legacy_return_derives_issue_from_request_type()
    {
        var reason = new ComplaintReason("Return", "Return", "Return", "Return", true, [new("CashRefund", "Refund")]);
        var tree = new ComplaintReasonTree(3, [reason]);
        Selected(tree.Select(new("SO", "SKU", "QR", 0, null, null, IssueType: "Damaged", RequestType: "Return", SettlementMethod: "CashRefund")), reason, "CashRefund", "Refund");
    }
    [Fact, Trait("CaseId", "REASON-SELECT-05"), Trait("Classification", "A")]
    public void Explicit_selection_requires_a_configuration_version()
        => ReasonTreeFixture.Invalid(() => ReasonTreeFixture.Tree.Select(ReasonTreeFixture.Request with { ReasonVersion = null }), "Thiếu phiên bản cấu hình lý do.");
    [Fact, Trait("CaseId", "REASON-SELECT-06"), Trait("Classification", "A")]
    public void Disabled_reason_cannot_be_selected_by_its_existing_code()
        => ReasonTreeFixture.Invalid(() => new ComplaintReasonTree(3, [ReasonTreeFixture.Damaged with { IsActive = false }]).Select(ReasonTreeFixture.Request), "Vui lòng chọn lý do phù hợp với loại yêu cầu.");
    [Fact, Trait("CaseId", "REASON-SELECT-07"), Trait("Classification", "A")]
    public void Explicit_issue_must_match_the_configured_reason()
        => ReasonTreeFixture.Invalid(() => ReasonTreeFixture.Tree.Select(ReasonTreeFixture.Request with { IssueType = "Shortage" }), "Vui lòng chọn lý do phù hợp với loại yêu cầu.");
    [Fact, Trait("CaseId", "REASON-SELECT-08"), Trait("Classification", "A")]
    public void Financial_handling_cannot_disagree_with_the_settlement_method()
        => ReasonTreeFixture.Invalid(() => ReasonTreeFixture.Tree.Select(ReasonTreeFixture.Request with { RequestedHandling = "DebtOffset", SettlementMethod = "CashRefund" }), "Hình thức xử lý không phù hợp với lý do hoặc thanh toán của đơn.");
    [Fact, Trait("CaseId", "REASON-SELECT-09"), Trait("Classification", "A")]
    public void Handling_absent_from_the_selected_reason_is_rejected()
        => ReasonTreeFixture.Invalid(() => ReasonTreeFixture.Tree.Select(ReasonTreeFixture.Request with { RequestedHandling = "CashRefund", SettlementMethod = "CashRefund" }), "Hình thức xử lý không phù hợp với lý do hoặc thanh toán của đơn.");
    [Fact, Trait("CaseId", "REASON-SELECT-10"), Trait("Classification", "B")]
    public void Immediately_previous_configuration_version_requires_reload()
    {
        var error = Assert.Throws<ComplaintOperationException>(() => ReasonTreeFixture.Tree.Select(ReasonTreeFixture.Request with { ReasonVersion = 2 }));
        Assert.Equal("complaint_reasons_changed", error.Code); Assert.Equal("Danh sách lý do đã thay đổi. Vui lòng tải lại và chọn lại hình thức xử lý.", error.Message);
    }
}

// Filtering has no abnormal input contract; retain its real observable case without inventing a quota.
[Trait("ProductionMethod", "ComplaintReasonTree.Active()")]
public sealed class ComplaintReasonActiveTests
{
    [Fact, Trait("CaseId", "REASON-ACTIVE-01"), Trait("Classification", "N")]
    public void Filters_disabled_reasons_without_mutating_the_original_tree()
    {
        var enabled = ReasonTreeFixture.Damaged; var disabled = enabled with { Code = "hidden", IsActive = false };
        var tree = new ComplaintReasonTree(3, [disabled, enabled]); var result = tree.Active();
        Assert.Equal(3, result.Version); Assert.Same(enabled, Assert.Single(result.Reasons)); Assert.Equal(new[] { disabled, enabled }, tree.Reasons);
    }
}
