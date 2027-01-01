using FSCM.Application.Features.Complaints;
using FSCM.UnitTests.Storage;
using static FSCM.UnitTests.Complaints.ComplaintFixture;

namespace FSCM.UnitTests.Complaints;

[Trait("ProductionMethod", "ComplaintService.GetAsync(Guid id, Guid actor, string role, CancellationToken ct)")]
public sealed class ComplaintGetTests
{
    // Partial: one selection, one missing-match branch and one provider-failure scenario.
    [Fact, Trait("CaseId", "COMPLAINT-GET-01"), Trait("Classification", "N")]
    public async Task Matching_complaint_is_returned_unchanged_with_the_requested_scope()
    {
        using var f = new ComplaintFixture(); var result = await f.Read(); Assert.Same(f.Store.Results[0], result); Assert.Equal(Id, result.Id); Assert.Equal("KN-0001", result.Code); Assert.Equal("Open", result.Status);
        Assert.Equal(OrderId, result.SalesOrderId); Assert.Equal(1m, result.RequestedQuantity); Assert.Equal((Actor, "Admin"), Assert.Single(f.Store.Calls).Argument); f.NoMutation();
    }
    [Fact, Trait("CaseId", "COMPLAINT-GET-02"), Trait("Classification", "A")]
    public async Task Provider_failure_is_preserved()
    {
        using var f = new ComplaintFixture(); var failure = new IOException("complaint read failed"); f.Store.Failure = failure; f.Store.FailingMethod = "ListAsync";
        Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => f.Read())); f.NoMutation();
    }
    [Fact, Trait("CaseId", "COMPLAINT-GET-03"), Trait("Classification", "B")]
    public async Task Zero_matching_complaints_returns_the_current_not_found_error()
    {
        using var f = new ComplaintFixture(); f.Store.Results.Clear(); var error = await Assert.ThrowsAsync<ComplaintOperationException>(() => f.Read()); Assert.Equal("not_found", error.Code); Assert.Equal("Complaint was not found.", error.Message); f.NoMutation();
    }
}

[Trait("ProductionMethod", "ComplaintService.RequestEvidenceAsync(Guid id, Guid actor, string reason, CancellationToken ct)")]
public sealed class ComplaintRequestEvidenceTests
{
    [Fact, Trait("CaseId", "COMPLAINT-REQUESTEVIDENCE-01"), Trait("Classification", "N")]
    public async Task Evidence_request_is_forwarded_inside_the_transaction_then_the_current_result_is_loaded()
    {
        using var f = new ComplaintFixture(); f.Store.Results[0] = f.Store.Results[0] with { ReviewStatus = "UnderReview", EvidenceRequestReason = "Supply photo", Version = 2 };
        var result = await f.Request(); Assert.Same(f.Store.Results[0], result); Assert.Equal("Supply photo", result.EvidenceRequestReason); Assert.Equal(2, result.Version);
        Assert.Equal((Id, Actor, " Supply photo ", Now), Assert.Single(f.Store.EvidenceRequests)); Assert.Equal(1, f.Store.Transactions);
        Assert.Equal(new[] { "ExecuteInTransactionAsync", "RequestEvidenceAsync", "ListAsync" }, f.Store.Calls.Select(c => c.Method)); f.Tokens();
    }
    [Fact, Trait("CaseId", "COMPLAINT-REQUESTEVIDENCE-02"), Trait("Classification", "A")]
    public async Task Request_provider_failure_stops_before_the_followup_read()
    {
        using var f = new ComplaintFixture(); var failure = new IOException("request failed"); f.Store.Failure = failure; f.Store.FailingMethod = "RequestEvidenceAsync";
        Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => f.Request())); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "ListAsync"); f.NoMutation();
    }
    [Fact, Trait("CaseId", "COMPLAINT-REQUESTEVIDENCE-03"), Trait("Classification", "A")]
    public async Task Followup_read_failure_is_preserved_after_the_request_has_been_forwarded()
    {
        using var f = new ComplaintFixture(); var failure = new IOException("readback failed"); f.Store.Failure = failure; f.Store.FailingMethod = "ListAsync";
        Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => f.Request())); Assert.Equal((Id, Actor, " Supply photo ", Now), Assert.Single(f.Store.EvidenceRequests)); Assert.Equal(1, f.Store.Transactions); f.Tokens();
    }
    [Fact, Trait("CaseId", "COMPLAINT-REQUESTEVIDENCE-04"), Trait("Classification", "B")]
    public async Task Zero_matching_followup_results_is_reported_after_forwarding_the_request()
    {
        using var f = new ComplaintFixture(); f.Store.Results.Clear(); var error = await Assert.ThrowsAsync<ComplaintOperationException>(() => f.Request()); Assert.Equal("not_found", error.Code); Assert.Equal("Complaint was not found.", error.Message);
        Assert.Single(f.Store.EvidenceRequests); Assert.Equal(1, f.Store.Transactions); f.Tokens();
    }
}

[Trait("ProductionMethod", "ComplaintService.AddEvidenceAsync(Guid complaintId, Guid actor, ImageUpload upload, CancellationToken ct)")]
public sealed class ComplaintAddEvidenceGuards
{
    [Fact, Trait("CaseId", "COMPLAINT-ADDEVIDENCE-01"), Trait("Classification", "A")]
    public async Task Unknown_owned_complaint_is_rejected_before_image_validation()
    {
        using var f = new ComplaintFixture(); f.Store.Header = null; var upload = FakeImageFactory.Png(); using var content = upload.Content;
        await f.ImageError(() => f.Service.AddEvidenceAsync(Id, Actor, upload, f.Token), "not_found", "Không tìm thấy khiếu nại của bạn."); Assert.Single(f.Store.Calls);
    }
    [Theory, Trait("CaseId", "COMPLAINT-ADDEVIDENCE-CLOSED"), Trait("Classification", "A")]
    [InlineData("Approved")]
    [InlineData("Rejected")]
    [InlineData("Resolved")]
    [InlineData("Cancelled")]
    public async Task Closed_claim_status_prevents_appending_evidence(string status)
    {
        using var f = new ComplaintFixture(); f.Store.Header!.Status = status; var upload = FakeImageFactory.Png(); using var content = upload.Content;
        await f.ImageError(() => f.Service.AddEvidenceAsync(Id, Actor, upload, f.Token), "validation_error", "Khiếu nại đã có kết quả, không thể bổ sung ảnh."); Assert.Single(f.Store.Calls);
    }
    [Fact, Trait("CaseId", "COMPLAINT-ADDEVIDENCE-06"), Trait("Classification", "B")]
    public async Task Count_equal_to_the_current_image_limit_blocks_another_upload()
    {
        using var f = new ComplaintFixture(); for (var i = 0; i < 4; i++) { var image = f.Evidence(Guid.NewGuid()); image.BlobKey = "claim/" + i; }
        var upload = FakeImageFactory.Png(); using var content = upload.Content;
        await f.ImageError(() => f.Service.AddEvidenceAsync(Id, Actor, upload, f.Token), "validation_error", "Mỗi khiếu nại được tối đa 5 ảnh bằng chứng."); Assert.Equal(5, f.Store.Evidence.Count);
    }
    [Fact, Trait("CaseId", "COMPLAINT-ADDEVIDENCE-07"), Trait("Classification", "B")]
    public async Task Count_already_one_above_the_current_limit_also_blocks_another_upload()
    {
        using var f = new ComplaintFixture(); for (var i = 0; i < 5; i++) { var image = f.Evidence(Guid.NewGuid()); image.BlobKey = "claim/" + i; }
        var upload = FakeImageFactory.Png(); using var content = upload.Content;
        await f.ImageError(() => f.Service.AddEvidenceAsync(Id, Actor, upload, f.Token), "validation_error", "Mỗi khiếu nại được tối đa 5 ảnh bằng chứng."); Assert.Equal(6, f.Store.Evidence.Count);
    }
}
