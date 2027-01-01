using FSCM.Application.Features.Storage;
using FSCM.Application.Features.WriteOffs;
using FSCM.Domain.Entities;
namespace FSCM.UnitTests.WriteOffs;
internal sealed class WriteOffFixture : IDisposable
{
    internal static readonly Guid Id = Guid.Parse("c9000000-0000-0000-0000-000000000001");
    internal static readonly Guid Actor = Guid.Parse("c9000000-0000-0000-0000-000000000002");
    internal static readonly Guid Attachment = Guid.Parse("c9000000-0000-0000-0000-000000000003");
    internal static readonly DateTimeOffset At = new(2027, 1, 11, 3, 0, 0, TimeSpan.Zero);
    private readonly CancellationTokenSource cancellation = new();
    internal CancellationToken Token => cancellation.Token;
    internal List<string> Trace { get; } = [];
    internal EvidenceStore Store { get; }
    internal EvidenceImages Images { get; }
    internal WriteOffService Service => new(Store, new ImageUploadService(Images), new Clock());
    internal WriteOffFixture() { Store = new(Trace); Images = new(Trace); }
    internal WriteOffAttachment Seed()
    { var row = new WriteOffAttachment { Id = Attachment, WriteOffId = Id, UploadedByUserId = Actor, FileName = "evidence.png", ContentType = "image/png", BlobUrl = "evidence/key01", UploadedAt = At.AddDays(-1) }; Store.Rows.Add(row); return row; }
    internal void Unchanged()
    { Assert.Equal("Draft", Store.Document?.Status); Assert.Equal("WO-0001", Store.Document?.WriteOffCode); Assert.Equal(At.AddDays(-1), Store.Document?.UpdatedAt); Assert.All(Store.Tokens, t => Assert.Equal(Token, t)); Assert.All(Images.Tokens, t => Assert.Equal(Token, t)); }
    public void Dispose() => cancellation.Dispose();
    private sealed class Clock : TimeProvider { public override DateTimeOffset GetUtcNow() => At; }
    internal sealed class EvidenceStore(List<string> trace) : IWriteOffStore
    {
        internal WriteOff? Document = new() { Id = Id, WriteOffCode = "WO-0001", WarehouseId = Guid.Parse("c9000000-0000-0000-0000-000000000004"), CreatedByUserId = Actor, Status = "Draft", CreatedAt = At.AddDays(-1), UpdatedAt = At.AddDays(-1) };
        internal List<WriteOffAttachment> Rows = [];
        internal List<CancellationToken> Tokens = [];
        internal string? Failing;
        internal IOException Failure = new("evidence provider unavailable");
        private void Call(string name, CancellationToken ct) { trace.Add(name); Tokens.Add(ct); if (Failing == name) throw Failure; }
        public Task<WriteOff?> FindAsync(Guid id, CancellationToken ct) { Assert.Equal(Id, id); Call("Find", ct); return Task.FromResult(Document); }
        public Task AddAttachmentAsync(WriteOffAttachment row, CancellationToken ct)
        { Call("Add", ct); Rows.Add(row); return Task.CompletedTask; }
        public Task<IReadOnlyCollection<WriteOffAttachment>> ListAttachmentsAsync(Guid id, CancellationToken ct)
        { Assert.Equal(Id, id); Call("List", ct); return Task.FromResult<IReadOnlyCollection<WriteOffAttachment>>(Rows.Where(x => x.WriteOffId == id).OrderBy(x => x.UploadedAt).ToArray()); }
        public Task<WriteOffAttachment?> FindAttachmentAsync(Guid id, Guid attachment, CancellationToken ct)
        { Assert.Equal(Id, id); Assert.Equal(Attachment, attachment); Call("FindAttachment", ct); return Task.FromResult(Rows.SingleOrDefault(x => x.Id == attachment && x.WriteOffId == id)); }
        public Task RemoveAttachmentAsync(WriteOffAttachment row, CancellationToken ct) { Call("Remove", ct); Rows.Remove(row); return Task.CompletedTask; }
    }
    internal sealed class EvidenceImages(List<string> trace) : IImageStorage
    {
        internal string? Failing;
        internal IOException Failure = new("blob provider unavailable");
        internal List<(ImageCategory Category, string Key)> Calls = [];
        internal List<CancellationToken> Tokens = [];
        internal byte[]? UploadedBytes;
        internal string? UploadedName, UploadedType;
        internal long UploadedSize;
        public bool IsConfigured => true;
        public async Task<StoredImage> UploadAsync(ImageCategory category, ImageUpload upload, CancellationToken ct)
        {
            trace.Add("Upload"); Tokens.Add(ct); Calls.Add((category, "evidence/uploaded"));
            if (Failing == "Upload") throw Failure;
            using var bytes = new MemoryStream(); await upload.Content.CopyToAsync(bytes, ct);
            UploadedBytes = bytes.ToArray(); UploadedName = upload.FileName; UploadedType = upload.ContentType; UploadedSize = upload.SizeBytes;
            return new("evidence/uploaded", upload.FileName, upload.ContentType, upload.SizeBytes);
        }
        public string GetReadUrl(ImageCategory category, string key)
        { trace.Add("ReadUrl"); Calls.Add((category, key)); if (Failing == "ReadUrl") throw Failure; return "https://test.blob/WriteOffAttachment/" + key; }
        public Task DeleteAsync(ImageCategory category, string key, CancellationToken ct)
        { trace.Add("DeleteBlob"); Calls.Add((category, key)); Tokens.Add(ct); if (Failing == "DeleteBlob") throw Failure; return Task.CompletedTask; }
    }
}
