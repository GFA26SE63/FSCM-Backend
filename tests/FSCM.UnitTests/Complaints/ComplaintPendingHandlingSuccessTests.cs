using FSCM.Application.Features.Complaints;
using static FSCM.UnitTests.Complaints.ComplaintFixture;
namespace FSCM.UnitTests.Complaints;
[Trait("ProductionMethod", "ComplaintService.ProcessPendingHandlingAsync(PendingComplaintHandling pending, CancellationToken ct)")]
public sealed class ComplaintPendingHandlingSuccessTests
{
    private const string Note = "Kho đã đối chiếu và ghi sổ hàng về.";
    private static PendingComplaintHandling Receipt(decimal quantity = 1) => new(Id, Actor, 1, Guid.NewGuid(), "PN-01", quantity, Now);
    private static PendingComplaintHandling Financial() => new(Id, Actor, 1, null, null, null, null);
    private static void ReadyFinancial(ComplaintTransitionFixture f)
    {
        var claim = f.Prepare("Approved", handled: true, amount: 0) with { FinalUnitPrice = 0, PhysicalHandlingCompleted = true };
        f.Claim.Store.Results[0] = claim;
    }
    private static void ReceiptCall(ComplaintTransitionFixture f, PendingComplaintHandling pending)
    {
        var expected = new CompleteRequestHandlingData(1, pending.ActualQuantity!.Value, Now, Note, "PN-01");
        Assert.Equal((Id, Actor, expected, Now), f.Claim.Store.Calls.Single(c => c.Method == "CompleteHandlingAsync").Argument);
        Assert.Equal(1, f.Claim.Store.Transactions); Assert.Empty(f.Notices.Rows);
    }
    [Fact, Trait("CaseId", "COMPLAINT-PENDING-03"), Trait("Classification", "N")]
    public async Task Posted_receipt_maps_quantity_time_code_and_version_into_handling_before_completion()
    {
        using var f = new ComplaintTransitionFixture(); ComplaintHandlingSuccessTests.Prepare(f, "Replacement", note: Note); var pending = Receipt();
        await f.Service.ProcessPendingHandlingAsync(pending, f.Claim.Token);
        ReceiptCall(f, pending); Assert.True(Assert.Single(f.Claim.Store.Results).PhysicalHandlingCompleted);
        Assert.Empty(f.Claim.Store.Settlements); f.CompletionHeld();
    }
    [Fact, Trait("CaseId", "COMPLAINT-PENDING-04"), Trait("Classification", "B")]
    public async Task Financial_pending_item_with_zero_adjustment_records_a_zero_settlement()
    {
        using var f = new ComplaintTransitionFixture(); ReadyFinancial(f);
        await f.Service.ProcessPendingHandlingAsync(Financial(), f.Claim.Token);
        Assert.Equal("Resolved", Assert.Single(f.Claim.Store.Results).Status);
        Assert.Equal((Id, 0m, 0m, (Guid?)null, Now, f.Claim.Token), Assert.Single(f.Claim.Store.Settlements));
        f.CompletionHeld(); Assert.Empty(f.Notices.Rows);
    }
    [Fact, Trait("CaseId", "COMPLAINT-PENDING-05"), Trait("Classification", "A")]
    public async Task Receipt_handling_provider_failure_stops_before_completion()
    {
        using var f = new ComplaintTransitionFixture(); ComplaintHandlingSuccessTests.Prepare(f, "Replacement", note: Note);
        var error = new IOException("handling unavailable"); f.Claim.Store.FailingMethod = "CompleteHandlingAsync"; f.Claim.Store.Failure = error;
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.Service.ProcessPendingHandlingAsync(Receipt(), f.Claim.Token)));
        Assert.Empty(f.Completion.Store.Reads); Assert.Empty(f.Claim.Store.Settlements);
    }
    [Fact, Trait("CaseId", "COMPLAINT-PENDING-06"), Trait("Classification", "A")]
    public async Task Completion_failure_is_propagated_after_reading_the_current_financial_claim()
    {
        using var f = new ComplaintTransitionFixture(); var current = f.Prepare("Resolved", handled: true); f.Claim.Store.Results[0] = current;
        var error = new IOException("completion unavailable"); f.Completion.Store.ReadFailure = error;
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.Service.ProcessPendingHandlingAsync(Financial(), f.Claim.Token)));
        Assert.Empty(f.Claim.Store.Settlements); Assert.Single(f.Completion.Store.Reads); Assert.Empty(f.Notices.Rows);
    }
    [Fact, Trait("CaseId", "COMPLAINT-PENDING-07"), Trait("Classification", "A")]
    public async Task Financial_settlement_write_failure_stops_before_order_completion()
    {
        using var f = new ComplaintTransitionFixture(); ReadyFinancial(f); var error = new IOException("settlement unavailable");
        f.Claim.Store.FailingMethod = "RecordSettlementAsync"; f.Claim.Store.Failure = error;
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.Service.ProcessPendingHandlingAsync(Financial(), f.Claim.Token)));
        Assert.Empty(f.Completion.Store.Reads); Assert.Empty(f.Claim.Store.Settlements);
    }
    [Fact, Trait("CaseId", "COMPLAINT-PENDING-08"), Trait("Classification", "B")]
    public async Task Posted_zero_quantity_is_forwarded_and_financially_settled_as_counted()
    {
        using var f = new ComplaintTransitionFixture(); ComplaintHandlingSuccessTests.Prepare(f, quantity: 0, note: Note); var pending = Receipt(0);
        await f.Service.ProcessPendingHandlingAsync(pending, f.Claim.Token); ReceiptCall(f, pending);
        var result = Assert.Single(f.Claim.Store.Results); Assert.Equal(0m, result.HandledQuantity); Assert.Equal("Resolved", result.Status);
        Assert.Equal(0m, Assert.Single(f.Claim.Store.Settlements).Offset); f.CompletionHeld();
    }
    [Fact, Trait("CaseId", "COMPLAINT-PENDING-09"), Trait("Classification", "B")]
    public async Task Stale_financial_queue_item_observes_an_already_resolved_claim_without_settling_twice()
    {
        using var f = new ComplaintTransitionFixture(); var current = f.Prepare("Resolved", handled: true) with { Version = 3, FinancialAdjustmentApplied = true };
        f.Claim.Store.Results[0] = current;
        await f.Service.ProcessPendingHandlingAsync(Financial(), f.Claim.Token);
        Assert.Equal(current, Assert.Single(f.Claim.Store.Results)); Assert.Empty(f.Claim.Store.Settlements); f.CompletionHeld();
    }
    [Fact, Trait("CaseId", "COMPLAINT-PENDING-10"), Trait("Classification", "B")]
    public async Task Stale_receipt_queue_version_is_forwarded_and_the_store_conflict_is_not_hidden()
    {
        using var f = new ComplaintTransitionFixture(); ComplaintHandlingSuccessTests.Prepare(f, "Replacement", note: Note);
        f.Claim.Store.Results[0] = f.Claim.Store.Results[0] with { Version = 2 };
        var error = ComplaintOperationException.Conflict("Yêu cầu đã thay đổi, hãy tải lại.");
        f.Claim.Store.FailingMethod = "CompleteHandlingAsync"; f.Claim.Store.Failure = error; var pending = Receipt();
        Assert.Same(error, await Assert.ThrowsAsync<ComplaintOperationException>(() => f.Service.ProcessPendingHandlingAsync(pending, f.Claim.Token)));
        ReceiptCall(f, pending); Assert.False(Assert.Single(f.Claim.Store.Results).PhysicalHandlingCompleted); Assert.Empty(f.Completion.Store.Reads);
    }
}
