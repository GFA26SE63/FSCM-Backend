using FSCM.Application.Features.Complaints;
using static FSCM.UnitTests.Complaints.ComplaintFixture;

namespace FSCM.UnitTests.Complaints;

[Trait("ProductionMethod", "ComplaintService.SaveReasonsAsync(ComplaintReasonTree tree, Guid actor, CancellationToken ct)")]
public sealed class ComplaintSaveReasonsTests
{
    [Fact, Trait("CaseId", "COMPLAINT-SAVEREASONS-01"), Trait("Classification", "N")]
    public async Task Names_are_trimmed_before_saving_while_the_callers_tree_remains_unchanged()
    {
        using var f = new ComplaintFixture(); var input = ComplaintFixture.Reasons(); var result = await f.Save(input); Assert.Same(f.Store.SavedResult, result); Assert.Equal(3, result.Version); Assert.Equal("Missing cartons", result.Reasons[0].Name);
        var saved = Assert.Single(f.Store.SavedReasons); Assert.Equal(Actor, saved.Actor); Assert.Equal(Now, saved.At); Assert.Equal(2, saved.Tree.Version); Assert.Equal("Missing cartons", saved.Tree.Reasons[0].Name); Assert.Equal("Send goods", saved.Tree.Reasons[0].Options[0].Name);
        Assert.Equal("  Missing cartons  ", input.Reasons[0].Name); Assert.Equal("  Send goods  ", input.Reasons[0].Options[0].Name); Assert.NotSame(input, saved.Tree); Assert.Single(f.Store.Calls); f.Tokens();
    }

    [Fact, Trait("CaseId", "COMPLAINT-SAVEREASONS-02"), Trait("Classification", "N")]
    public async Task The_same_reason_name_is_allowed_in_different_request_types_and_inactive_rows_are_kept()
    {
        using var f = new ComplaintFixture(); var tree = new ComplaintReasonTree(2, [new("Shortage", " Issue ", "Complaint", "Shortage", true, [new("Replacement", " Goods ")]), new("Return", "Issue", "Return", "Return", false, [new("CashRefund", " Refund ")])]);
        f.Store.SavedResult = new(3, [new("Shortage", "Issue", "Complaint", "Shortage", true, [new("Replacement", "Goods")]), new("Return", "Issue", "Return", "Return", false, [new("CashRefund", "Refund")])]);
        var result = await f.Save(tree); Assert.Equal(3, result.Version); Assert.Equal(new[] { "Complaint", "Return" }, result.Reasons.Select(r => r.RequestType)); var saved = Assert.Single(f.Store.SavedReasons).Tree;
        Assert.Equal(new[] { "Issue", "Issue" }, saved.Reasons.Select(r => r.Name)); Assert.Equal(new[] { true, false }, saved.Reasons.Select(r => r.IsActive)); Assert.Equal("Refund", saved.Reasons[1].Options[0].Name); f.Tokens();
    }

    [Fact, Trait("CaseId", "COMPLAINT-SAVEREASONS-03"), Trait("Classification", "A")]
    public async Task Duplicate_reason_codes_are_rejected_case_insensitively()
    {
        using var f = new ComplaintFixture(); var tree = new ComplaintReasonTree(2, [new("Shortage", "One", "Complaint", "Shortage", true, [new("Replacement", "Goods")]), new("shortage", "Two", "Complaint", "Shortage", true, [new("Replacement", "Goods")])]); var error = await Assert.ThrowsAsync<ComplaintOperationException>(() => f.Save(tree)); Assert.Equal("validation_error", error.Code); Assert.Equal("Mã lý do không hợp lệ hoặc bị trùng.", error.Message); f.NoMutation(); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "COMPLAINT-SAVEREASONS-04"), Trait("Classification", "A")]
    public async Task Duplicate_trimmed_names_within_the_same_request_type_are_rejected()
    {
        using var f = new ComplaintFixture(); var tree = new ComplaintReasonTree(2, [new("Shortage", "Issue", "Complaint", "Shortage", true, [new("Replacement", "Goods")]), new("Damaged", " issue ", "Complaint", "Damaged", true, [new("Replacement", "Goods")])]); var error = await Assert.ThrowsAsync<ComplaintOperationException>(() => f.Save(tree)); Assert.Equal("validation_error", error.Code); Assert.Equal("Tên lý do phải có 1–150 ký tự và không trùng trong cùng loại yêu cầu.", error.Message); f.NoMutation(); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "COMPLAINT-SAVEREASONS-05"), Trait("Classification", "A")]
    public async Task Duplicate_handling_codes_with_different_labels_are_rejected()
    {
        using var f = new ComplaintFixture(); var tree = new ComplaintReasonTree(2, [new("Shortage", "Issue", "Complaint", "Shortage", true, [new("Replacement", "Goods"), new("Replacement", "Other goods")])]); var error = await Assert.ThrowsAsync<ComplaintOperationException>(() => f.Save(tree)); Assert.Equal("validation_error", error.Code); Assert.Equal("Mã và tên hình thức xử lý không được trùng trong cùng lý do.", error.Message); f.NoMutation(); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "COMPLAINT-SAVEREASONS-06"), Trait("Classification", "A")]
    public async Task Issue_type_must_match_its_request_type()
    {
        using var f = new ComplaintFixture(); var tree = new ComplaintReasonTree(2, [new("Shortage", "Issue", "Return", "Shortage", true, [new("Replacement", "Goods")])]); var error = await Assert.ThrowsAsync<ComplaintOperationException>(() => f.Save(tree)); Assert.Equal("validation_error", error.Code); Assert.Equal("Nhóm lý do không phù hợp với loại yêu cầu.", error.Message); f.NoMutation(); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "COMPLAINT-SAVEREASONS-07"), Trait("Classification", "B")]
    public async Task Zero_reasons_is_rejected_before_the_store_is_called()
    {
        using var f = new ComplaintFixture(); var tree = new ComplaintReasonTree(2, []); var error = await Assert.ThrowsAsync<ComplaintOperationException>(() => f.Save(tree)); Assert.Equal("validation_error", error.Code); Assert.Equal("Cần ít nhất một lý do hợp lệ.", error.Message); f.NoMutation(); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "COMPLAINT-SAVEREASONS-08"), Trait("Classification", "B")]
    public async Task Reason_name_at_150_characters_is_saved_after_trimming()
    {
        using var f = new ComplaintFixture(); var name = new string('n', 150); var tree = ComplaintFixture.Reasons(" " + name + " "); f.Store.SavedResult = new(3, [new("Shortage", name, "Complaint", "Shortage", true, [new("Replacement", "Send goods")])]);
        var result = await f.Save(tree); Assert.Equal(name, result.Reasons[0].Name); var saved = Assert.Single(f.Store.SavedReasons); Assert.Equal(name, saved.Tree.Reasons[0].Name); Assert.Equal(Now, saved.At); Assert.Equal(Actor, saved.Actor); f.Tokens();
    }

    [Fact, Trait("CaseId", "COMPLAINT-SAVEREASONS-09"), Trait("Classification", "B")]
    public async Task Reason_name_at_151_characters_is_rejected()
    {
        using var f = new ComplaintFixture(); var tree = ComplaintFixture.Reasons(new string('n', 151)); var error = await Assert.ThrowsAsync<ComplaintOperationException>(() => f.Save(tree)); Assert.Equal("validation_error", error.Code); Assert.Equal("Tên lý do phải có 1–150 ký tự và không trùng trong cùng loại yêu cầu.", error.Message); f.NoMutation(); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "COMPLAINT-SAVEREASONS-10"), Trait("Classification", "B")]
    public async Task Zero_handling_options_is_rejected()
    {
        using var f = new ComplaintFixture(); var tree = new ComplaintReasonTree(2, [new("Shortage", "Issue", "Complaint", "Shortage", true, [])]); var error = await Assert.ThrowsAsync<ComplaintOperationException>(() => f.Save(tree)); Assert.Equal("validation_error", error.Code); Assert.Equal("Mỗi lý do cần có hình thức xử lý hợp lệ với tên từ 1–150 ký tự.", error.Message); f.NoMutation(); Assert.Empty(f.Store.Calls);
    }

}
