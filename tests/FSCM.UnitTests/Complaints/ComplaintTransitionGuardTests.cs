using FSCM.Application.Features.Complaints;
using static FSCM.UnitTests.Complaints.ComplaintFixture;
namespace FSCM.UnitTests.Complaints;

// Provider guards complement transition cases using controlled stores below real collaborators.
[Trait("ProductionMethod", "ComplaintService.ResolveAsync(Guid id, Guid actor, ResolveComplaintData data, CancellationToken ct)")]
public sealed class ComplaintResolveGuardTests
{
    [Theory, InlineData("COMPLAINT-RESOLVE-01", "ExecuteInTransactionAsync", 1), InlineData("COMPLAINT-RESOLVE-02", "ResolveAsync", 2), Trait("Classification", "A")]
    public async Task Provider_failure_during_rejection_prevents_completion_and_notifications(string caseId, string failing, int calls)
    {
        using var f = new ComplaintFixture(); var data = new ResolveComplaintData("Insufficient evidence", Approved: false); var error = new IOException("complaint rejection unavailable"); f.Store.FailingMethod = failing; f.Store.Failure = error;
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.Service.ResolveAsync(Id, Actor, data, f.Token))); Assert.Equal(new[] { "ExecuteInTransactionAsync", "ResolveAsync" }.Take(calls), f.Store.Calls.Select(c => c.Method));
        if (calls == 2) Assert.Equal((Id, Actor, data, Now), f.Store.Calls[1].Argument); Assert.Equal(1, f.Store.Transactions); Assert.Equal("Open", Assert.Single(f.Store.Results).Status); f.NoMutation();
    }
}

[Trait("ProductionMethod", "ComplaintService.CompleteHandlingAsync(Guid id, Guid actor, CompleteRequestHandlingData data, CancellationToken ct)")]
public sealed class ComplaintHandlingGuardTests
{
    [Theory, InlineData("COMPLAINT-HANDLING-01", "ExecuteInTransactionAsync", 1), InlineData("COMPLAINT-HANDLING-02", "CompleteHandlingAsync", 2), Trait("Classification", "A")]
    public async Task Provider_failure_prevents_financial_settlement_and_completion(string caseId, string failing, int calls)
    {
        using var f = new ComplaintFixture(); var data = new CompleteRequestHandlingData(1, 1, Now, "Warehouse posted", "PN-01"); var error = new IOException("physical handling unavailable"); f.Store.FailingMethod = failing; f.Store.Failure = error;
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.Service.CompleteHandlingAsync(Id, Actor, data, f.Token))); Assert.Equal(new[] { "ExecuteInTransactionAsync", "CompleteHandlingAsync" }.Take(calls), f.Store.Calls.Select(c => c.Method));
        if (calls == 2) Assert.Equal((Id, Actor, data, Now), f.Store.Calls[1].Argument); Assert.Equal(1, f.Store.Transactions); Assert.Equal("Open", Assert.Single(f.Store.Results).Status); f.NoMutation();
    }
}

[Trait("ProductionMethod", "ComplaintService.CancelAsync(Guid id, Guid actor, CancellationToken ct)")]
public sealed class ComplaintCancellationGuardTests
{
    [Theory, InlineData("COMPLAINT-CANCEL-01", "ExecuteInTransactionAsync", 1), InlineData("COMPLAINT-CANCEL-02", "CancelAsync", 2), Trait("Classification", "A")]
    public async Task Provider_failure_prevents_readback_completion_and_notification(string caseId, string failing, int calls)
    {
        using var f = new ComplaintFixture(); var error = new IOException("complaint cancellation unavailable"); f.Store.FailingMethod = failing; f.Store.Failure = error;
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.Service.CancelAsync(Id, Actor, f.Token))); Assert.Equal(new[] { "ExecuteInTransactionAsync", "CancelAsync" }.Take(calls), f.Store.Calls.Select(c => c.Method));
        if (calls == 2) Assert.Equal((Id, Actor, Now), f.Store.Calls[1].Argument); Assert.Equal(1, f.Store.Transactions); Assert.Equal("Open", Assert.Single(f.Store.Results).Status); f.NoMutation();
    }
}

[Trait("ProductionMethod", "ComplaintService.ProcessPendingHandlingAsync(PendingComplaintHandling pending, CancellationToken ct)")]
public sealed class ComplaintPendingHandlingGuardTests
{
    [Theory, InlineData("COMPLAINT-PENDING-01", "ExecuteInTransactionAsync", 1), InlineData("COMPLAINT-PENDING-02", "ListAsync", 2), Trait("Classification", "A")]
    public async Task Pending_financial_handling_provider_failure_prevents_completion(string caseId, string failing, int calls)
    {
        using var f = new ComplaintFixture(); var pending = new PendingComplaintHandling(Id, Actor, 1, null, null, null, null); var error = new IOException("pending handling unavailable"); f.Store.FailingMethod = failing; f.Store.Failure = error;
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.Service.ProcessPendingHandlingAsync(pending, f.Token))); Assert.Equal(new[] { "ExecuteInTransactionAsync", "ListAsync" }.Take(calls), f.Store.Calls.Select(c => c.Method));
        if (calls == 2) Assert.Equal((Actor, "Admin"), f.Store.Calls[1].Argument); Assert.Equal(1, f.Store.Transactions); Assert.Equal("Open", Assert.Single(f.Store.Results).Status); f.NoMutation();
    }
}

internal sealed partial class ComplaintCaseStore
{
    internal ComplaintResult? TransitionResult;
    private ComplaintResult ApplyTransition()
    {
        var result = TransitionResult ?? throw new InvalidOperationException("Configure a transition result for this test.");
        Results.Clear(); Results.Add(result); return result;
    }
    public Task<ComplaintResult> ResolveAsync(Guid id, Guid actor, ResolveComplaintData data, DateTimeOffset now, CancellationToken ct)
    { Call(nameof(ResolveAsync), (id, actor, data, now), ct); return Task.FromResult(ApplyTransition()); }
    public Task<ComplaintResult> CompleteHandlingAsync(Guid id, Guid actor, CompleteRequestHandlingData data, DateTimeOffset now, CancellationToken ct)
    { Call(nameof(CompleteHandlingAsync), (id, actor, data, now), ct); return Task.FromResult(ApplyTransition()); }
    public Task CancelAsync(Guid id, Guid actor, DateTimeOffset now, CancellationToken ct)
    { Call(nameof(CancelAsync), (id, actor, now), ct); ApplyTransition(); return Task.CompletedTask; }
}
