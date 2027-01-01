using FSCM.Application.Features.Complaints;
using static FSCM.UnitTests.Complaints.ComplaintFixture;
namespace FSCM.UnitTests.Complaints;
// Seven distinct command/read/completion/cancellation outcomes. The Application method has no
// quantity, version or text validation to provide three further independent cases.
[Trait("ProductionMethod", "ComplaintService.CancelAsync(Guid id, Guid actor, CancellationToken ct)")]
public sealed class ComplaintCancellationSuccessTests
{
    private static ComplaintResult Prepare(ComplaintTransitionFixture f)
    {
        var result = f.Claim.Store.Results[0] with { Status = "Cancelled", ReviewStatus = "Cancelled", Version = 2,
            ApprovedQuantity = null, ResolutionType = null, ApprovedSettlementMethod = null, AdjustmentAmount = 0 };
        f.Claim.Store.TransitionResult = result; return result;
    }
    [Fact, Trait("CaseId", "COMPLAINT-CANCEL-03"), Trait("Classification", "N")]
    public async Task Cancellation_rechecks_completion_and_returns_the_owned_cancelled_claim()
    {
        using var f = new ComplaintTransitionFixture(); var expected = Prepare(f);
        Assert.Equal(expected, await f.Service.CancelAsync(Id, Actor, f.Claim.Token)); f.CompletionHeld();
        Assert.Equal((Id, Actor, Now), f.Claim.Store.Calls.Single(c => c.Method == "CancelAsync").Argument);
        Assert.Equal(2, f.Claim.Store.Calls.Count(c => c.Method == "ListAsync"));
        Assert.All(f.Claim.Store.Calls.Where(c => c.Method == "ListAsync"), c => Assert.Equal((Actor, "Retailer"), c.Argument)); Assert.Empty(f.Notices.Rows);
    }
    [Fact, Trait("CaseId", "COMPLAINT-CANCEL-04"), Trait("Classification", "A")]
    public async Task First_readback_failure_stops_before_order_completion()
    {
        using var f = new ComplaintTransitionFixture(); Prepare(f); var error = new IOException("claim read unavailable");
        f.Claim.Store.FailingMethod = "ListAsync"; f.Claim.Store.Failure = error;
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.Service.CancelAsync(Id, Actor, f.Claim.Token)));
        Assert.Equal("Cancelled", Assert.Single(f.Claim.Store.Results).Status); Assert.Empty(f.Completion.Store.Reads); Assert.Empty(f.Notices.Rows);
    }
    [Fact, Trait("CaseId", "COMPLAINT-CANCEL-05"), Trait("Classification", "A")]
    public async Task Completion_provider_failure_prevents_the_final_readback()
    {
        using var f = new ComplaintTransitionFixture(); Prepare(f); var error = new IOException("completion unavailable"); f.Completion.Store.ReadFailure = error;
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.Service.CancelAsync(Id, Actor, f.Claim.Token)));
        Assert.Equal(1, f.Claim.Store.Calls.Count(c => c.Method == "ListAsync")); Assert.Single(f.Completion.Store.Reads); Assert.Empty(f.Completion.Points.Store.Reads);
    }
    [Fact, Trait("CaseId", "COMPLAINT-CANCEL-06"), Trait("Classification", "A")]
    public async Task Final_readback_failure_propagates_after_the_completion_check()
    {
        using var f = new ComplaintTransitionFixture(); Prepare(f); var error = new IOException("final read unavailable");
        f.Claim.Store.FailingMethod = "ListAsync"; f.Claim.Store.FailureOccurrence = 2; f.Claim.Store.Failure = error;
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.Service.CancelAsync(Id, Actor, f.Claim.Token)));
        Assert.Equal(2, f.Claim.Store.Calls.Count(c => c.Method == "ListAsync")); f.CompletionHeld(); Assert.Equal("Cancelled", Assert.Single(f.Claim.Store.Results).Status);
    }
    [Fact, Trait("CaseId", "COMPLAINT-CANCEL-07"), Trait("Classification", "B")]
    public async Task Cancellation_before_transaction_entry_leaves_the_claim_open()
    {
        using var f = new ComplaintTransitionFixture(); Prepare(f); using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => f.Service.CancelAsync(Id, Actor, cancellation.Token));
        Assert.Equal(cancellation.Token, error.CancellationToken); Assert.Equal("ExecuteInTransactionAsync", Assert.Single(f.Claim.Store.Calls).Method);
        Assert.Equal("Open", Assert.Single(f.Claim.Store.Results).Status); Assert.Empty(f.Completion.Store.Reads);
    }
}
