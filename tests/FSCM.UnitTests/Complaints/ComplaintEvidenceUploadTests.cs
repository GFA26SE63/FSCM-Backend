using FSCM.Application.Features.Storage;
using FSCM.UnitTests.Storage;
using static FSCM.UnitTests.Complaints.ComplaintFixture;
namespace FSCM.UnitTests.Complaints;
[Trait("ProductionMethod", "ComplaintService.AddEvidenceAsync(Guid complaintId, Guid actor, ImageUpload upload, CancellationToken ct)")]
public sealed class ComplaintEvidenceUploadTests
{
    private static async Task Uploaded(ComplaintFixture f, int total)
    {
        var upload = FakeImageFactory.Png(" evidence.png "); using var content = upload.Content;
        var result = await f.Service.AddEvidenceAsync(Id, Actor, upload, f.Token);
        var row = Assert.Single(f.Store.AddedEvidence); Assert.NotEqual(Guid.Empty, row.Id);
        Assert.Equal(Id, row.ReceiptDiscrepancyId); Assert.Equal(Actor, row.UploadedByUserId);
        Assert.Equal("claim/uploaded", row.BlobKey); Assert.Equal("evidence.png", row.FileName); Assert.Equal("image/png", row.ContentType); Assert.Equal(Now, row.UploadedAt);
        Assert.Equal(row.Id, result.Id); Assert.Equal("evidence.png", result.FileName); Assert.Equal("image/png", result.ContentType);
        Assert.Equal("https://images.test/claim/uploaded", result.Url); Assert.Equal(Now, result.UploadedAt);
        Assert.Equal(total, f.Store.Evidence.Count); Assert.Equal("Submitted", f.Store.Header!.Status);
        Assert.Equal((ImageCategory.ClaimEvidence, "evidence.png", "image/png", 12L, f.Token), Assert.Single(f.Images.Uploads));
        Assert.Equal(12, f.Images.UploadedBytes!.Length); Assert.Empty(f.Images.Deletes);
        Assert.Equal(["FindOwnedComplaintAsync", "MaxEvidenceImagesAsync", "ListEvidenceAsync", "AddEvidenceAsync"], f.Store.Calls.Select(c => c.Method));
    }
    [Fact, Trait("CaseId", "COMPLAINT-ADDEVIDENCE-08"), Trait("Classification", "N")]
    public async Task Open_claim_appends_uploaded_evidence_with_actor_and_timestamp()
    {
        using var f = new ComplaintFixture(); var original = Assert.Single(f.Store.Evidence);
        await Uploaded(f, 2); Assert.Contains(original, f.Store.Evidence); Assert.Equal("claim/image", original.BlobKey);
    }
    [Fact, Trait("CaseId", "COMPLAINT-ADDEVIDENCE-09"), Trait("Classification", "A")]
    public async Task Blob_provider_failure_does_not_append_an_evidence_row()
    {
        using var f = new ComplaintFixture(); var error = new IOException("upload unavailable"); f.Images.UploadFailure = error;
        var upload = FakeImageFactory.Png(); using var content = upload.Content;
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.Service.AddEvidenceAsync(Id, Actor, upload, f.Token)));
        Assert.Single(f.Store.Evidence); Assert.Empty(f.Store.AddedEvidence); Assert.Empty(f.Images.Reads); Assert.Empty(f.Images.Deletes);
        Assert.Single(f.Images.Uploads); Assert.Equal("Submitted", f.Store.Header!.Status);
    }
    [Fact, Trait("CaseId", "COMPLAINT-ADDEVIDENCE-10"), Trait("Classification", "B")]
    public async Task Upload_at_one_below_the_limit_fills_the_last_available_evidence_slot()
    {
        using var f = new ComplaintFixture(); for (var i = 0; i < 3; i++) f.Evidence(Guid.NewGuid());
        await Uploaded(f, 5); Assert.Equal(5, f.Store.Evidence.Count);
    }
}
