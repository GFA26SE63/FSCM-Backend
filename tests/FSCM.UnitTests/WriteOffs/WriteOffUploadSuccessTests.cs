using FSCM.Application.Features.Storage;
using FSCM.Application.Features.WriteOffs;
using FSCM.UnitTests.Storage;
using static FSCM.UnitTests.WriteOffs.WriteOffFixture;
namespace FSCM.UnitTests.WriteOffs;
[Trait("ProductionMethod", "WriteOffService.AddAttachmentAsync(Guid writeOffId, Guid actor, ImageUpload upload, CancellationToken ct)")]
public sealed class WriteOffUploadSuccessTests
{
    private static void Stored(WriteOffFixture f, WriteOffAttachmentResult result, int expectedCount = 1)
    {
        Assert.Equal(expectedCount, f.Store.Rows.Count); var row = Assert.Single(f.Store.Rows.Where(x => x.BlobUrl == "evidence/uploaded"));
        Assert.NotEqual(Guid.Empty, row.Id); Assert.Equal(Id, row.WriteOffId); Assert.Equal(Actor, row.UploadedByUserId);
        Assert.Equal("evidence.png", row.FileName); Assert.Equal("image/png", row.ContentType); Assert.Equal(At, row.UploadedAt);
        Assert.Equal(row.Id, result.Id); Assert.Equal("evidence.png", result.FileName); Assert.Equal("image/png", result.ContentType);
        Assert.Equal("https://test.blob/WriteOffAttachment/evidence/uploaded", result.Url); Assert.Equal(At, result.UploadedAt);
        Assert.Equal(12, f.Images.UploadedBytes!.Length); Assert.Equal(12L, f.Images.UploadedSize);
        Assert.Equal("evidence.png", f.Images.UploadedName); Assert.Equal("image/png", f.Images.UploadedType);
        Assert.Equal(["Find", "Upload", "Add", "ReadUrl"], f.Trace); f.Unchanged();
    }
    private static async Task Invalid(WriteOffFixture f, ImageUpload upload, string message)
    {
        var error = await Assert.ThrowsAsync<ImageStorageException>(() => f.Service.AddAttachmentAsync(Id, Actor, upload, f.Token));
        Assert.Equal("validation_error", error.Code); Assert.Equal(message, error.Message);
        Assert.Empty(f.Store.Rows); Assert.Empty(f.Images.Calls); Assert.Equal(["Find"], f.Trace); f.Unchanged();
    }
    [Fact, Trait("CaseId", "WRITEOFF-UPLOAD-03"), Trait("Classification", "N")]
    public async Task Valid_image_is_uploaded_then_persisted_with_actor_and_timestamp()
    {
        using var f = new WriteOffFixture(); var upload = FakeImageFactory.Png(" evidence.png "); using var content = upload.Content;
        Stored(f, await f.Service.AddAttachmentAsync(Id, Actor, upload, f.Token));
    }
    [Fact, Trait("CaseId", "WRITEOFF-UPLOAD-04"), Trait("Classification", "N")]
    public async Task Additional_evidence_is_appended_without_replacing_existing_attachment()
    {
        using var f = new WriteOffFixture(); var previous = f.Seed(); var upload = FakeImageFactory.Png("evidence.png"); using var content = upload.Content;
        Stored(f, await f.Service.AddAttachmentAsync(Id, Actor, upload, f.Token), 2);
        Assert.Same(previous, f.Store.Rows.Single(x => x.Id == Attachment)); Assert.Equal("evidence/key01", previous.BlobUrl);
    }
    [Fact, Trait("CaseId", "WRITEOFF-UPLOAD-05"), Trait("Classification", "A")]
    public async Task Blob_failure_prevents_persistence()
    {
        using var f = new WriteOffFixture(); f.Images.Failing = "Upload"; var upload = FakeImageFactory.Png(); using var content = upload.Content;
        Assert.Same(f.Images.Failure, await Assert.ThrowsAsync<IOException>(() => f.Service.AddAttachmentAsync(Id, Actor, upload, f.Token)));
        Assert.Empty(f.Store.Rows); Assert.Equal(["Find", "Upload"], f.Trace); f.Unchanged();
    }
    [Fact, Trait("CaseId", "WRITEOFF-UPLOAD-06"), Trait("Classification", "A")]
    public async Task Persistence_failure_is_propagated_after_blob_upload_without_inventing_cleanup()
    {
        using var f = new WriteOffFixture(); f.Store.Failing = "Add"; var upload = FakeImageFactory.Png(); using var content = upload.Content;
        Assert.Same(f.Store.Failure, await Assert.ThrowsAsync<IOException>(() => f.Service.AddAttachmentAsync(Id, Actor, upload, f.Token)));
        Assert.Empty(f.Store.Rows); Assert.Equal(12, f.Images.UploadedBytes!.Length);
        Assert.Equal(["Find", "Upload", "Add"], f.Trace); f.Unchanged();
    }
    [Fact, Trait("CaseId", "WRITEOFF-UPLOAD-07"), Trait("Classification", "A")]
    public async Task Read_URL_failure_does_not_undo_the_already_persisted_attachment()
    {
        using var f = new WriteOffFixture(); f.Images.Failing = "ReadUrl"; var upload = FakeImageFactory.Png("evidence.png"); using var content = upload.Content;
        Assert.Same(f.Images.Failure, await Assert.ThrowsAsync<IOException>(() => f.Service.AddAttachmentAsync(Id, Actor, upload, f.Token)));
        var row = Assert.Single(f.Store.Rows); Assert.Equal("evidence/uploaded", row.BlobUrl); Assert.Equal(Actor, row.UploadedByUserId); Assert.Equal(At, row.UploadedAt);
        Assert.Equal(["Find", "Upload", "Add", "ReadUrl"], f.Trace); f.Unchanged();
    }
    [Fact, Trait("CaseId", "WRITEOFF-UPLOAD-08"), Trait("Classification", "B")]
    public async Task Zero_declared_bytes_are_rejected_before_blob_upload()
    {
        using var f = new WriteOffFixture(); var upload = FakeImageFactory.Png(); using var content = upload.Content;
        await Invalid(f, upload with { SizeBytes = 0 }, "Ảnh rỗng.");
    }
    [Fact, Trait("CaseId", "WRITEOFF-UPLOAD-09"), Trait("Classification", "B")]
    public async Task Exactly_ten_declared_MiB_is_accepted_and_actual_buffer_size_is_forwarded()
    {
        using var f = new WriteOffFixture(); var upload = FakeImageFactory.Png("evidence.png"); using var content = upload.Content;
        Stored(f, await f.Service.AddAttachmentAsync(Id, Actor, upload with { SizeBytes = 10 * 1024 * 1024 }, f.Token));
    }
    [Fact, Trait("CaseId", "WRITEOFF-UPLOAD-10"), Trait("Classification", "B")]
    public async Task One_byte_over_the_declared_limit_is_rejected_before_blob_upload()
    {
        using var f = new WriteOffFixture(); var upload = FakeImageFactory.Png(); using var content = upload.Content;
        await Invalid(f, upload with { SizeBytes = 10 * 1024 * 1024 + 1 }, "Ảnh vượt quá 10 MB.");
    }
}
