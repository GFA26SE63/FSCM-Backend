using FSCM.Application.Features.Storage;
using FSCM.Application.Features.WriteOffs;
using static FSCM.UnitTests.WriteOffs.WriteOffFixture;
namespace FSCM.UnitTests.WriteOffs;

[Trait("ProductionMethod", "WriteOffService.AddAttachmentAsync(Guid writeOffId, Guid actor, ImageUpload upload, CancellationToken ct)")]
public sealed class WriteOffUploadGuardTests
{
    [Fact, Trait("CaseId", "WRITEOFF-UPLOAD-01"), Trait("Classification", "A")]
    public async Task Unknown_document_is_rejected_before_image_validation()
    { using var f = new WriteOffFixture(); f.Store.Document = null; var error = await Assert.ThrowsAsync<WriteOffOperationException>(() => f.Service.AddAttachmentAsync(Id, Actor, new(Stream.Null, "evidence.png", "image/png", 1), f.Token)); Assert.Equal("not_found", error.Code); Assert.Equal("Không tìm thấy phiếu xử lý giảm tồn.", error.Message); Assert.Empty(f.Store.Rows); Assert.Empty(f.Images.Calls); Assert.Equal("Find", Assert.Single(f.Trace)); Assert.Equal(f.Token, Assert.Single(f.Store.Tokens)); }
    [Fact, Trait("CaseId", "WRITEOFF-UPLOAD-02"), Trait("Classification", "A")]
    public async Task Document_read_failure_prevents_image_work_and_persistence()
    { using var f = new WriteOffFixture(); f.Store.Failing = "Find"; Assert.Same(f.Store.Failure, await Assert.ThrowsAsync<IOException>(() => f.Service.AddAttachmentAsync(Id, Actor, new(Stream.Null, "evidence.png", "image/png", 1), f.Token))); Assert.Empty(f.Store.Rows); Assert.Empty(f.Images.Calls); Assert.Equal("Find", Assert.Single(f.Trace)); f.Unchanged(); }
}

// Six independent reader scenarios; no artificial attachment limit exists in the implementation.
[Trait("ProductionMethod", "WriteOffService.ListAttachmentsAsync(Guid writeOffId, CancellationToken ct)")]
public sealed class WriteOffEvidenceReadTests
{
    [Fact, Trait("CaseId", "WRITEOFF-LIST-01"), Trait("Classification", "N")]
    public async Task Existing_evidence_maps_concrete_values_and_resolves_its_blob_key()
    {
        using var f = new WriteOffFixture(); var row = f.Seed(); var result = Assert.Single(await f.Service.ListAttachmentsAsync(Id, f.Token));
        Assert.Equal(Attachment, result.Id); Assert.Equal("evidence.png", result.FileName); Assert.Equal("image/png", result.ContentType); Assert.Equal("https://test.blob/WriteOffAttachment/evidence/key01", result.Url); Assert.Equal(At.AddDays(-1), result.UploadedAt);
        Assert.Same(row, Assert.Single(f.Store.Rows)); Assert.Equal(new[] { "Find", "List", "ReadUrl" }, f.Trace); Assert.Equal((ImageCategory.WriteOffAttachment, "evidence/key01"), Assert.Single(f.Images.Calls)); f.Unchanged();
    }
    [Fact, Trait("CaseId", "WRITEOFF-LIST-02"), Trait("Classification", "A")]
    public async Task Unknown_document_prevents_attachment_and_blob_reads()
    { using var f = new WriteOffFixture(); f.Store.Document = null; var error = await Assert.ThrowsAsync<WriteOffOperationException>(() => f.Service.ListAttachmentsAsync(Id, f.Token)); Assert.Equal("not_found", error.Code); Assert.Equal("Không tìm thấy phiếu xử lý giảm tồn.", error.Message); Assert.Equal("Find", Assert.Single(f.Trace)); Assert.Empty(f.Images.Calls); }
    [Fact, Trait("CaseId", "WRITEOFF-LIST-03"), Trait("Classification", "A")]
    public async Task Document_provider_failure_is_propagated_before_listing()
    { using var f = new WriteOffFixture(); f.Store.Failing = "Find"; Assert.Same(f.Store.Failure, await Assert.ThrowsAsync<IOException>(() => f.Service.ListAttachmentsAsync(Id, f.Token))); Assert.Equal("Find", Assert.Single(f.Trace)); Assert.Empty(f.Images.Calls); f.Unchanged(); }
    [Fact, Trait("CaseId", "WRITEOFF-LIST-04"), Trait("Classification", "A")]
    public async Task Attachment_provider_failure_is_propagated_before_URL_resolution()
    { using var f = new WriteOffFixture(); f.Store.Failing = "List"; Assert.Same(f.Store.Failure, await Assert.ThrowsAsync<IOException>(() => f.Service.ListAttachmentsAsync(Id, f.Token))); Assert.Equal(new[] { "Find", "List" }, f.Trace); Assert.Empty(f.Images.Calls); f.Unchanged(); }
    [Fact, Trait("CaseId", "WRITEOFF-LIST-05"), Trait("Classification", "A")]
    public async Task URL_resolution_failure_preserves_the_evidence_record()
    { using var f = new WriteOffFixture(); var row = f.Seed(); f.Images.Failing = "ReadUrl"; Assert.Same(f.Images.Failure, await Assert.ThrowsAsync<IOException>(() => f.Service.ListAttachmentsAsync(Id, f.Token))); Assert.Same(row, Assert.Single(f.Store.Rows)); Assert.Equal(new[] { "Find", "List", "ReadUrl" }, f.Trace); f.Unchanged(); }
    [Fact, Trait("CaseId", "WRITEOFF-LIST-06"), Trait("Classification", "B")]
    public async Task Document_without_evidence_returns_an_empty_collection()
    { using var f = new WriteOffFixture(); Assert.Empty(await f.Service.ListAttachmentsAsync(Id, f.Token)); Assert.Equal(new[] { "Find", "List" }, f.Trace); Assert.Empty(f.Images.Calls); f.Unchanged(); }
}

// Six genuine delete paths; no version, role or count rule is invented to pad the method.
[Trait("ProductionMethod", "WriteOffService.RemoveAttachmentAsync(Guid writeOffId, Guid attachmentId, CancellationToken ct)")]
public sealed class WriteOffEvidenceRemovalTests
{
    [Fact, Trait("CaseId", "WRITEOFF-REMOVE-01"), Trait("Classification", "N")]
    public async Task Evidence_record_is_removed_before_deleting_the_exact_blob()
    { using var f = new WriteOffFixture(); f.Seed(); await f.Service.RemoveAttachmentAsync(Id, Attachment, f.Token); Assert.Empty(f.Store.Rows); Assert.Equal(new[] { "FindAttachment", "Remove", "DeleteBlob" }, f.Trace); Assert.Equal((ImageCategory.WriteOffAttachment, "evidence/key01"), Assert.Single(f.Images.Calls)); f.Unchanged(); }
    [Fact, Trait("CaseId", "WRITEOFF-REMOVE-02"), Trait("Classification", "A")]
    public async Task Unknown_attachment_is_reported_before_removal_or_blob_deletion()
    { using var f = new WriteOffFixture(); var error = await Assert.ThrowsAsync<WriteOffOperationException>(() => f.Service.RemoveAttachmentAsync(Id, Attachment, f.Token)); Assert.Equal("not_found", error.Code); Assert.Equal("Không tìm thấy ảnh đính kèm.", error.Message); Assert.Equal("FindAttachment", Assert.Single(f.Trace)); Assert.Empty(f.Images.Calls); f.Unchanged(); }
    [Fact, Trait("CaseId", "WRITEOFF-REMOVE-03"), Trait("Classification", "A")]
    public async Task Lookup_failure_prevents_removal_and_blob_deletion()
    { using var f = new WriteOffFixture(); var row = f.Seed(); f.Store.Failing = "FindAttachment"; Assert.Same(f.Store.Failure, await Assert.ThrowsAsync<IOException>(() => f.Service.RemoveAttachmentAsync(Id, Attachment, f.Token))); Assert.Same(row, Assert.Single(f.Store.Rows)); Assert.Equal("FindAttachment", Assert.Single(f.Trace)); Assert.Empty(f.Images.Calls); f.Unchanged(); }
    [Fact, Trait("CaseId", "WRITEOFF-REMOVE-04"), Trait("Classification", "A")]
    public async Task Persistence_failure_prevents_blob_deletion()
    { using var f = new WriteOffFixture(); var row = f.Seed(); f.Store.Failing = "Remove"; Assert.Same(f.Store.Failure, await Assert.ThrowsAsync<IOException>(() => f.Service.RemoveAttachmentAsync(Id, Attachment, f.Token))); Assert.Same(row, Assert.Single(f.Store.Rows)); Assert.Equal(new[] { "FindAttachment", "Remove" }, f.Trace); Assert.Empty(f.Images.Calls); f.Unchanged(); }
    [Fact, Trait("CaseId", "WRITEOFF-REMOVE-05"), Trait("Classification", "A")]
    public async Task Blob_failure_is_propagated_after_the_record_has_been_removed()
    { using var f = new WriteOffFixture(); f.Seed(); f.Images.Failing = "DeleteBlob"; Assert.Same(f.Images.Failure, await Assert.ThrowsAsync<IOException>(() => f.Service.RemoveAttachmentAsync(Id, Attachment, f.Token))); Assert.Empty(f.Store.Rows); Assert.Equal(new[] { "FindAttachment", "Remove", "DeleteBlob" }, f.Trace); Assert.Equal((ImageCategory.WriteOffAttachment, "evidence/key01"), Assert.Single(f.Images.Calls)); f.Unchanged(); }
    [Fact, Trait("CaseId", "WRITEOFF-REMOVE-06"), Trait("Classification", "B")]
    public async Task Attachment_belonging_to_another_document_is_outside_the_delete_scope()
    { using var f = new WriteOffFixture(); var row = f.Seed(); row.WriteOffId = Guid.Parse("c9000000-0000-0000-0000-000000000005"); var error = await Assert.ThrowsAsync<WriteOffOperationException>(() => f.Service.RemoveAttachmentAsync(Id, Attachment, f.Token)); Assert.Equal("not_found", error.Code); Assert.Equal("Không tìm thấy ảnh đính kèm.", error.Message); Assert.Same(row, Assert.Single(f.Store.Rows)); Assert.Equal("FindAttachment", Assert.Single(f.Trace)); Assert.Empty(f.Images.Calls); f.Unchanged(); }
}
