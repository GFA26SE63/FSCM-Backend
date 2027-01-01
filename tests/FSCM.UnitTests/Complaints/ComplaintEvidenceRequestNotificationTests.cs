using FSCM.Application.Features.Complaints;
using static FSCM.UnitTests.Complaints.ComplaintFixture;

namespace FSCM.UnitTests.Complaints;

[Trait("ProductionMethod", "ComplaintService.RequestEvidenceAsync(Guid id, Guid actor, string reason, CancellationToken ct)")]
public sealed class ComplaintEvidenceRequestNotificationTests
{
    [Fact, Trait("CaseId", "COMPLAINT-REQUESTEVIDENCE-05"), Trait("Classification", "N")]
    public async Task Committed_request_notifies_the_retailer_with_the_trimmed_reason()
    {
        using var f = Prepare();
        var result = await Request(f);
        Readback(f, result);
        f.Notice("ComplaintEvidenceRequested", "Khiếu nại cần bổ sung bằng chứng",
            "Khiếu nại KN-0001 cần bổ sung bằng chứng: Supply photo");
        Assert.Empty(f.Completion.Store.Reads);
    }

    [Fact, Trait("CaseId", "COMPLAINT-REQUESTEVIDENCE-06"), Trait("Classification", "A")]
    public async Task Transaction_failure_prevents_command_readback_and_notification()
    {
        using var f = Prepare();
        var failure = new IOException("transaction unavailable");
        f.Claim.Store.FailingMethod = "ExecuteInTransactionAsync"; f.Claim.Store.Failure = failure;
        Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => Request(f)));
        Assert.Equal("ExecuteInTransactionAsync", Assert.Single(f.Claim.Store.Calls).Method);
        Assert.Empty(f.Claim.Store.EvidenceRequests); Assert.Empty(f.Notices.Tokens);
    }

    [Fact, Trait("CaseId", "COMPLAINT-REQUESTEVIDENCE-07"), Trait("Classification", "A")]
    public async Task Notification_owner_lookup_failure_does_not_repeat_the_committed_request()
    {
        using var f = Prepare();
        var failure = new IOException("retailer lookup unavailable"); f.Notices.OwnerFailure = failure;
        Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => Request(f)));
        Assert.Single(f.Claim.Store.EvidenceRequests); Assert.Equal(1, f.Claim.Store.Transactions);
        Assert.Single(f.Notices.Tokens); Assert.Empty(f.Notices.Rows); Assert.Equal(0, f.Notices.Saves);
    }

    [Fact, Trait("CaseId", "COMPLAINT-REQUESTEVIDENCE-08"), Trait("Classification", "A")]
    public async Task Notification_save_failure_is_propagated_after_the_request_and_readback()
    {
        using var f = Prepare();
        var failure = new IOException("notification write unavailable"); f.Notices.SaveFailure = failure;
        Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => Request(f)));
        Assert.Single(f.Claim.Store.EvidenceRequests); Assert.Equal(1, f.Claim.Store.Transactions);
        var row = Assert.Single(f.Notices.Rows);
        Assert.Equal("ComplaintEvidenceRequested", row.Type); Assert.Equal(Id, row.RelatedEntityId);
        Assert.Equal("Khiếu nại KN-0001 cần bổ sung bằng chứng: Supply photo", row.Message);
        Assert.Equal(1, f.Notices.Saves);
        Assert.Equal("ListAsync", f.Claim.Store.Calls.Last().Method);
    }

    [Fact, Trait("CaseId", "COMPLAINT-REQUESTEVIDENCE-09"), Trait("Classification", "B")]
    public async Task Cancelled_transaction_never_requests_more_evidence()
    {
        using var f = Prepare(); using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            f.Service.RequestEvidenceAsync(Id, Actor, " Supply photo ", cancellation.Token));
        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.Equal("ExecuteInTransactionAsync", Assert.Single(f.Claim.Store.Calls).Method);
        Assert.Empty(f.Claim.Store.EvidenceRequests); Assert.Empty(f.Notices.Tokens);
    }

    [Fact, Trait("CaseId", "COMPLAINT-REQUESTEVIDENCE-10"), Trait("Classification", "B")]
    public async Task Order_without_a_linked_retailer_user_still_returns_the_committed_request()
    {
        using var f = Prepare(); f.Notices.Owner = null;
        Readback(f, await Request(f));
        Assert.Single(f.Notices.Tokens); Assert.Empty(f.Notices.Rows); Assert.Equal(0, f.Notices.Saves);
        Assert.Empty(f.Completion.Store.Reads);
    }

    private static ComplaintTransitionFixture Prepare()
    {
        var f = new ComplaintTransitionFixture();
        f.Claim.Store.Results[0] = f.Claim.Store.Results[0] with {
            Status = "UnderReview", ReviewStatus = "UnderReview", EvidenceRequestReason = "Supply photo", Version = 2 };
        return f;
    }
    private static Task<ComplaintResult> Request(ComplaintTransitionFixture f) =>
        f.Service.RequestEvidenceAsync(Id, Actor, " Supply photo ", f.Claim.Token);
    private static void Readback(ComplaintTransitionFixture f, ComplaintResult result)
    {
        Assert.Same(f.Claim.Store.Results[0], result);
        Assert.Equal("UnderReview", result.Status); Assert.Equal(2, result.Version);
        Assert.Equal("Supply photo", result.EvidenceRequestReason);
        Assert.Equal((Id, Actor, " Supply photo ", Now), Assert.Single(f.Claim.Store.EvidenceRequests));
        Assert.Equal(new[] { "ExecuteInTransactionAsync", "RequestEvidenceAsync", "ListAsync" }, f.Claim.Store.Calls.Select(c => c.Method));
        f.Claim.Tokens();
    }
}
