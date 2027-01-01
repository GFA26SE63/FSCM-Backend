using FSCM.Application.Features.Complaints;
using static FSCM.UnitTests.Complaints.ComplaintFixture;
namespace FSCM.UnitTests.Complaints;
[Trait("ProductionMethod", "ComplaintService.ResolveAsync(Guid id, Guid actor, ResolveComplaintData data, CancellationToken ct)")]
public sealed class ComplaintResolveSuccessTests
{
    private static ResolveComplaintData Data(bool approved = true, string type = "FinancialAdjustment") =>
        new("Reviewed", Approved: approved, ApprovedQuantity: 1, SettlementMethod: type == "Replacement" ? "None" : "DebtOffset", ExpectedVersion: 1, ResolutionType: type);
    [Fact, Trait("CaseId", "COMPLAINT-RESOLVE-03"), Trait("Classification", "N")]
    public async Task Rejection_returns_the_saved_result_rechecks_completion_and_notifies_the_retailer()
    {
        using var f = new ComplaintTransitionFixture(); var expected = f.Prepare("Rejected"); var data = Data(false);
        Assert.Equal(expected, await f.Service.ResolveAsync(Id, Actor, data, f.Claim.Token)); f.CompletionHeld();
        f.Notice("ComplaintRejected", "Yêu cầu đã bị từ chối", "Khiếu nại KN-0001 đã bị từ chối. Xem kết quả xử lý để biết lý do.");
        Assert.Equal((Id, Actor, data, Now), f.Claim.Store.Calls.Single(c => c.Method == "ResolveAsync").Argument); Assert.Empty(f.Claim.Store.Settlements);
    }
    [Fact, Trait("CaseId", "COMPLAINT-RESOLVE-04"), Trait("Classification", "N")]
    public async Task Replacement_approval_skips_financial_settlement_and_sends_the_replacement_message()
    {
        using var f = new ComplaintTransitionFixture(); var expected = f.Prepare("Approved", "Replacement");
        Assert.Equal(expected, await f.Service.ResolveAsync(Id, Actor, Data(type: "Replacement"), f.Claim.Token)); f.CompletionHeld();
        Assert.Empty(f.Claim.Store.Settlements); f.Notice("ComplaintApproved", "Yêu cầu đã được chấp nhận", "Yêu cầu KN-0001 đã được duyệt giao bù hoặc đổi hàng. Xem hồ sơ để theo dõi.");
    }
    [Fact, Trait("CaseId", "COMPLAINT-RESOLVE-05"), Trait("Classification", "N")]
    public async Task Approval_waiting_for_physical_handling_preserves_its_pending_financial_state()
    {
        using var f = new ComplaintTransitionFixture(); var expected = f.Prepare("Approved");
        Assert.Equal(expected, await f.Service.ResolveAsync(Id, Actor, Data(), f.Claim.Token)); f.CompletionHeld();
        Assert.Empty(f.Claim.Store.Settlements); f.Notice("ComplaintApproved", "Yêu cầu đã được chấp nhận", "Yêu cầu KN-0001 đã được duyệt, đang chờ xác nhận xử lý hàng thực tế.");
    }
    [Fact, Trait("CaseId", "COMPLAINT-RESOLVE-06"), Trait("Classification", "B")]
    public async Task Zero_value_compensation_records_zero_settlement_without_financial_service_calls()
    {
        using var f = new ComplaintTransitionFixture(); f.Prepare("Approved", handled: true, amount: 0);
        f.Claim.Store.TransitionResult = f.Claim.Store.TransitionResult! with { FinalUnitPrice = 0 };
        var result = await f.Service.ResolveAsync(Id, Actor, Data(), f.Claim.Token);
        Assert.Equal("Resolved", result.Status); Assert.Equal(3, result.Version); Assert.True(result.FinancialAdjustmentApplied);
        Assert.Equal(0m, result.DebtOffsetAmount); Assert.Equal(0m, result.RefundAmount); Assert.Null(result.RefundId);
        Assert.Equal((Id, 0m, 0m, (Guid?)null, Now, f.Claim.Token), Assert.Single(f.Claim.Store.Settlements)); f.CompletionHeld();
        f.Notice("ComplaintApproved", "Yêu cầu đã được chấp nhận", "Yêu cầu KN-0001 đã được chốt; xem phần cấn trừ công nợ và phiếu hoàn tiền (nếu có).");
    }
    [Fact, Trait("CaseId", "COMPLAINT-RESOLVE-07"), Trait("Classification", "A")]
    public async Task Ready_nonzero_compensation_without_financial_services_is_a_conflict()
    {
        using var f = new ComplaintTransitionFixture(); f.Prepare("Approved", handled: true);
        var error = await Assert.ThrowsAsync<ComplaintOperationException>(() => f.Service.ResolveAsync(Id, Actor, Data(), f.Claim.Token));
        Assert.Equal("conflict", error.Code); Assert.Equal("Dịch vụ đối soát tài chính chưa sẵn sàng.", error.Message);
        Assert.Empty(f.Completion.Store.Reads); Assert.Empty(f.Notices.Rows); Assert.Empty(f.Claim.Store.Settlements);
    }
    [Fact, Trait("CaseId", "COMPLAINT-RESOLVE-08"), Trait("Classification", "A")]
    public async Task Completion_provider_failure_stops_before_notification()
    {
        using var f = new ComplaintTransitionFixture(); f.Prepare("Rejected"); var error = new IOException("completion unavailable"); f.Completion.Store.ReadFailure = error;
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.Service.ResolveAsync(Id, Actor, Data(false), f.Claim.Token)));
        Assert.Equal("Rejected", Assert.Single(f.Claim.Store.Results).Status); Assert.Empty(f.Notices.Rows); Assert.Empty(f.Completion.Points.Store.Reads);
    }
    [Fact, Trait("CaseId", "COMPLAINT-RESOLVE-09"), Trait("Classification", "A")]
    public async Task Notification_save_failure_propagates_after_the_resolution_and_completion_check()
    {
        using var f = new ComplaintTransitionFixture(); f.Prepare("Rejected"); var error = new IOException("notification unavailable"); f.Notices.SaveFailure = error;
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.Service.ResolveAsync(Id, Actor, Data(false), f.Claim.Token)));
        Assert.Equal("Rejected", Assert.Single(f.Claim.Store.Results).Status); f.CompletionHeld();
        Assert.Equal("ComplaintRejected", Assert.Single(f.Notices.Rows).Type); Assert.Equal(1, f.Notices.Saves);
    }
    [Fact, Trait("CaseId", "COMPLAINT-RESOLVE-10"), Trait("Classification", "A")]
    public async Task Settlement_record_failure_prevents_completion_and_notification()
    {
        using var f = new ComplaintTransitionFixture(); f.Prepare("Approved", handled: true, amount: 0);
        f.Claim.Store.TransitionResult = f.Claim.Store.TransitionResult! with { FinalUnitPrice = 0 };
        var error = new IOException("settlement unavailable"); f.Claim.Store.FailingMethod = "RecordSettlementAsync"; f.Claim.Store.Failure = error;
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.Service.ResolveAsync(Id, Actor, Data(), f.Claim.Token)));
        Assert.Empty(f.Completion.Store.Reads); Assert.Empty(f.Notices.Rows); Assert.Empty(f.Claim.Store.Settlements);
    }
}
