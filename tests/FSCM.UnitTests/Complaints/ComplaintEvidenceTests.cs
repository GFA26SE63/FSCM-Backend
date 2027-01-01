using FSCM.Application.Features.Storage;
using FSCM.Domain.Authorization;
using static FSCM.UnitTests.Complaints.ComplaintFixture;

namespace FSCM.UnitTests.Complaints;

[Trait("ProductionMethod", "ComplaintService.RemoveEvidenceAsync(Guid complaintId, Guid evidenceId, Guid actor, CancellationToken ct)")]
public sealed class ComplaintRemoveEvidenceTests
{
    [Fact, Trait("CaseId", "COMPLAINT-REMOVEEVIDENCE-01"), Trait("Classification", "N")]
    public async Task Removing_one_unreferenced_image_preserves_other_evidence_and_deletes_only_its_blob()
    {
        using var f = new ComplaintFixture(); var other = f.Evidence(Guid.Parse("b2000000-0000-0000-0000-000000000005")); other.BlobKey = "claim/other"; await f.Remove(); f.Removed(1); Assert.Same(other, Assert.Single(f.Store.Evidence)); Assert.Equal("claim/image", f.Store.Calls.Last().Argument);
    }

    [Fact, Trait("CaseId", "COMPLAINT-REMOVEEVIDENCE-02"), Trait("Classification", "N")]
    public async Task Blob_still_referenced_elsewhere_is_retained_after_the_evidence_record_is_removed()
    {
        using var f = new ComplaintFixture(); f.Store.BlobReferenced = true; await f.Remove(); f.Removed(deleted: false); Assert.Equal("claim/image", f.Store.Calls.Last().Argument);
    }

    [Fact, Trait("CaseId", "COMPLAINT-REMOVEEVIDENCE-03"), Trait("Classification", "A")]
    public async Task Approved_claim_does_not_allow_evidence_deletion()
    {
        using var f = new ComplaintFixture(); f.Store.Header!.Status = "Approved"; await f.ImageError(f.Remove, "validation_error", "Khiếu nại đã có kết quả, không thể xóa ảnh."); Assert.Single(f.Store.Evidence);
    }

    [Fact, Trait("CaseId", "COMPLAINT-REMOVEEVIDENCE-04"), Trait("Classification", "A")]
    public async Task Rejected_claim_does_not_allow_evidence_deletion()
    {
        using var f = new ComplaintFixture(); f.Store.Header!.Status = "Rejected"; await f.ImageError(f.Remove, "validation_error", "Khiếu nại đã có kết quả, không thể xóa ảnh."); Assert.Single(f.Store.Evidence);
    }

    [Fact, Trait("CaseId", "COMPLAINT-REMOVEEVIDENCE-05"), Trait("Classification", "A")]
    public async Task Other_retailers_claim_cannot_have_evidence_removed()
    {
        using var f = new ComplaintFixture(); f.Store.Header!.ReportedByRetailerUserId = OrderId; await f.ImageError(f.Remove, "not_found", "Không tìm thấy khiếu nại của bạn."); Assert.Single(f.Store.Calls); Assert.Single(f.Store.Evidence);
    }

    [Fact, Trait("CaseId", "COMPLAINT-REMOVEEVIDENCE-06"), Trait("Classification", "A")]
    public async Task Record_removal_failure_propagates_before_blob_cleanup()
    {
        using var f = new ComplaintFixture(); var failure = new IOException("record removal failed"); f.Store.Failure = failure; f.Store.FailingMethod = "RemoveEvidenceAsync";
        Assert.Same(failure, await Assert.ThrowsAsync<IOException>(f.Remove)); Assert.Single(f.Store.Evidence); f.NoMutation();
    }

    [Fact, Trait("CaseId", "COMPLAINT-REMOVEEVIDENCE-07"), Trait("Classification", "A")]
    public async Task Blob_cleanup_failure_is_swallowed_after_the_record_has_been_removed()
    {
        using var f = new ComplaintFixture(); f.Images.DeleteFailure = new IOException("blob unavailable"); await f.Remove(); f.Removed();
    }

    [Fact, Trait("CaseId", "COMPLAINT-REMOVEEVIDENCE-08"), Trait("Classification", "A")]
    public async Task Reference_lookup_failure_is_swallowed_after_the_record_has_been_removed()
    {
        using var f = new ComplaintFixture(); f.Store.Failure = new IOException("reference lookup failed"); f.Store.FailingMethod = "IsEvidenceBlobReferencedAsync"; await f.Remove(); f.Removed(deleted: false);
    }

    [Fact, Trait("CaseId", "COMPLAINT-REMOVEEVIDENCE-09"), Trait("Classification", "B")]
    public async Task Zero_matching_evidence_records_is_reported_without_blob_deletion()
    {
        using var f = new ComplaintFixture(); f.Store.Evidence.Clear(); await f.ImageError(f.Remove, "not_found", "Không tìm thấy ảnh bằng chứng."); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "IsEvidenceBlobReferencedAsync");
    }

    [Fact, Trait("CaseId", "COMPLAINT-REMOVEEVIDENCE-10"), Trait("Classification", "B")]
    public async Task Removing_the_last_evidence_leaves_zero_records_and_cleans_the_unreferenced_blob()
    {
        using var f = new ComplaintFixture(); await f.Remove(); f.Removed(); Assert.Empty(f.Store.Evidence);
    }

}

[Trait("ProductionMethod", "ComplaintService.ListEvidenceAsync(Guid complaintId, Guid actor, string role, CancellationToken ct)")]
public sealed class ComplaintListEvidenceTests
{
    [Fact, Trait("CaseId", "COMPLAINT-LISTEVIDENCE-01"), Trait("Classification", "N")]
    public async Task Admin_gets_all_image_metadata_and_read_URLs_in_provider_order()
    {
        using var f = new ComplaintFixture(); var second = f.Evidence(Guid.Parse("b2000000-0000-0000-0000-000000000005")); second.FileName = "second.png"; second.BlobKey = "claim/second";
        var result = (await f.ListEvidence()).ToArray(); Assert.Equal(new[] { EvidenceId, second.Id }, result.Select(e => e.Id)); Assert.Equal(new[] { "evidence.png", "second.png" }, result.Select(e => e.FileName)); Assert.Equal(new[] { "https://images.test/claim/image", "https://images.test/claim/second" }, result.Select(e => e.Url)); Assert.All(result, e => Assert.Equal("image/png", e.ContentType)); Assert.Equal(2, f.Images.Reads.Count); f.NoMutation();
    }

    [Fact, Trait("CaseId", "COMPLAINT-LISTEVIDENCE-02"), Trait("Classification", "N")]
    public async Task Retailer_ownership_is_checked_before_loading_the_evidence()
    {
        using var f = new ComplaintFixture(); f.EvidenceResult(Assert.Single(await f.ListEvidence(SystemRoles.Retailer)), f.Store.Evidence[0]); Assert.Equal(new[] { "FindOwnedComplaintAsync", "ListEvidenceAsync" }, f.Store.Calls.Select(c => c.Method)); Assert.Equal((Id, Actor), f.Store.Calls[0].Argument);
    }

    [Fact, Trait("CaseId", "COMPLAINT-LISTEVIDENCE-03"), Trait("Classification", "N")]
    public async Task Operator_can_read_evidence_without_the_retailer_ownership_query()
    {
        using var f = new ComplaintFixture(); f.Store.Header!.ReportedByRetailerUserId = OrderId; f.EvidenceResult(Assert.Single(await f.ListEvidence(SystemRoles.Operator)), f.Store.Evidence[0]); Assert.Single(f.Store.Calls); Assert.Equal("ListEvidenceAsync", f.Store.Calls[0].Method);
    }

    [Fact, Trait("CaseId", "COMPLAINT-LISTEVIDENCE-04"), Trait("Classification", "A")]
    public async Task Retailer_without_ownership_is_denied_before_listing_images()
    {
        using var f = new ComplaintFixture(); f.Store.Header!.ReportedByRetailerUserId = OrderId; await f.ImageError(() => f.ListEvidence(SystemRoles.Retailer), "not_found", "Không tìm thấy khiếu nại của bạn."); Assert.Single(f.Store.Calls); Assert.Empty(f.Images.Reads);
    }

    [Fact, Trait("CaseId", "COMPLAINT-LISTEVIDENCE-05"), Trait("Classification", "A")]
    public async Task Evidence_list_failure_propagates_without_URL_generation()
    {
        using var f = new ComplaintFixture(); var failure = new IOException("evidence unavailable"); f.Store.Failure = failure; f.Store.FailingMethod = "ListEvidenceAsync"; Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => f.ListEvidence())); Assert.Empty(f.Images.Reads); f.NoMutation();
    }

    [Fact, Trait("CaseId", "COMPLAINT-LISTEVIDENCE-06"), Trait("Classification", "A")]
    public async Task Read_URL_failure_is_preserved_without_mutating_evidence()
    {
        using var f = new ComplaintFixture(); var failure = new IOException("URL unavailable"); f.Images.ReadFailure = failure; Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => f.ListEvidence())); Assert.Single(f.Store.Evidence); f.NoMutation();
    }

    [Fact, Trait("CaseId", "COMPLAINT-LISTEVIDENCE-07"), Trait("Classification", "A")]
    public async Task Ownership_lookup_failure_propagates_before_loading_images()
    {
        using var f = new ComplaintFixture(); var failure = new IOException("ownership unavailable"); f.Store.Failure = failure; f.Store.FailingMethod = "FindOwnedComplaintAsync"; Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => f.ListEvidence(SystemRoles.Retailer))); Assert.Single(f.Store.Calls); f.NoMutation();
    }

    [Fact, Trait("CaseId", "COMPLAINT-LISTEVIDENCE-08"), Trait("Classification", "B")]
    public async Task Zero_evidence_returns_empty_without_generating_any_read_URL()
    {
        using var f = new ComplaintFixture(); f.Store.Evidence.Clear(); Assert.Empty(await f.ListEvidence()); Assert.Empty(f.Images.Reads); f.NoMutation();
    }

    [Fact, Trait("CaseId", "COMPLAINT-LISTEVIDENCE-09"), Trait("Classification", "B")]
    public async Task Exactly_one_image_is_projected_with_its_upload_time_and_category()
    {
        using var f = new ComplaintFixture(); f.EvidenceResult(Assert.Single(await f.ListEvidence()), f.Store.Evidence[0]); Assert.Equal((ImageCategory.ClaimEvidence, "claim/image"), Assert.Single(f.Images.Reads));
    }

    [Fact, Trait("CaseId", "COMPLAINT-LISTEVIDENCE-10"), Trait("Classification", "B")]
    public async Task Persisted_evidence_above_the_current_upload_limit_is_still_listed()
    {
        using var f = new ComplaintFixture(); for (var i = 0; i < 5; i++) { var row = f.Evidence(Guid.NewGuid()); row.BlobKey = "claim/" + i; }
        var result = await f.ListEvidence(); Assert.Equal(6, result.Count); Assert.Equal(6, f.Images.Reads.Count); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "MaxEvidenceImagesAsync"); f.NoMutation();
    }

}
