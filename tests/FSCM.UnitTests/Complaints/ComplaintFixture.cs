using FSCM.Application.Features.Complaints;
using FSCM.Application.Features.Loyalty;
using FSCM.Application.Features.Orders;
using FSCM.Application.Features.Storage;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.Complaints;

internal sealed class ComplaintFixture : IDisposable
{
    internal static readonly DateTimeOffset Now = new(2027, 1, 11, 3, 0, 0, TimeSpan.Zero);
    internal static readonly Guid Id = Guid.Parse("b2000000-0000-0000-0000-000000000001");
    internal static readonly Guid Actor = Guid.Parse("b2000000-0000-0000-0000-000000000002");
    internal static readonly Guid EvidenceId = Guid.Parse("b2000000-0000-0000-0000-000000000003");
    internal static readonly Guid OrderId = Guid.Parse("b2000000-0000-0000-0000-000000000004");
    private readonly CancellationTokenSource cancellation = new();
    internal CancellationToken Token => cancellation.Token;
    internal ComplaintCaseStore Store { get; } = new();
    internal ComplaintCaseImages Images { get; } = new();
    internal ComplaintService Service => new(Store,
        // These required services are never executed by the isolated targets below; strict stores fail on any call.
        new OrderCompletionService(new ComplaintUnusedCompletion(), new LoyaltyAccrualService(new ComplaintUnusedAccrual(), new Clock()), new Clock()),
        new Clock(), new ImageUploadService(Images));
    internal ComplaintFixture()
    {
        Store.Header = new() { Id = Id, SalesOrderId = OrderId, ReportedByRetailerUserId = Actor, Code = "KN-0001", Status = "Submitted", ReportedAt = Now.AddDays(-1) };
        Store.Results.Add(Result()); Evidence();
    }
    internal static ComplaintResult Result() => new(Id, "KN-0001", "DH-0000000001", "10005000", "Corner store", "SKU01", "Milk", 10, 9, "Shortage", "Open", null,
        "Missing carton", null, Now.AddDays(-1), null, FinalUnitPrice: 100, SalesOrderId: OrderId, ReviewStatus: "Submitted") { RequestedQuantity = 1, Version = 1 };
    internal ComplaintEvidence Evidence(Guid? id = null)
    {
        var row = new ComplaintEvidence { Id = id ?? EvidenceId, ReceiptDiscrepancyId = Id, UploadedByUserId = Actor, FileName = "evidence.png", ContentType = "image/png", BlobKey = "claim/image", UploadedAt = Now.AddHours(-1) };
        Store.Evidence.Add(row); return row;
    }
    internal static ComplaintReasonTree Reasons(string name = "  Missing cartons  ") => new(2, [new("Shortage", name, "Complaint", "Shortage", true, [new("Replacement", "  Send goods  ")])]);
    internal Task Remove() => Service.RemoveEvidenceAsync(Id, EvidenceId, Actor, Token);
    internal Task<IReadOnlyCollection<ComplaintEvidenceResult>> ListEvidence(string role = SystemRoles.Admin) => Service.ListEvidenceAsync(Id, Actor, role, Token);
    internal Task<ComplaintResult> Read() => Service.GetAsync(Id, Actor, SystemRoles.Admin, Token);
    internal Task<ComplaintResult> Request(string reason = " Supply photo ") => Service.RequestEvidenceAsync(Id, Actor, reason, Token);
    internal Task<ComplaintReasonTree> Save(ComplaintReasonTree? tree = null) => Service.SaveReasonsAsync(tree ?? Reasons(), Actor, Token);
    internal async Task ImageError(Func<Task> action, string code, string message)
    { var error = await Assert.ThrowsAsync<ImageStorageException>(action); Assert.Equal(code, error.Code); Assert.Equal(message, error.Message); NoMutation(); }
    internal void NoMutation()
    { Assert.Empty(Store.Removals); Assert.Empty(Store.AddedEvidence); Assert.Empty(Images.Deletes); Assert.Empty(Store.SavedReasons); Assert.Empty(Store.EvidenceRequests); Tokens(); }
    internal void Tokens()
    { Assert.All(Store.Calls, c => Assert.Equal(Token, c.Token)); Assert.All(Images.Deletes, c => Assert.Equal(Token, c.Token)); }
    internal void Removed(int remaining = 0, bool deleted = true)
    {
        Assert.Equal(remaining, Store.Evidence.Count); var removal = Assert.Single(Store.Removals); Assert.Equal((Id, EvidenceId, Actor, Now), removal);
        Assert.DoesNotContain(Store.Evidence, e => e.Id == EvidenceId); Assert.Equal("Submitted", Store.Header!.Status); Assert.Equal(Now.AddDays(-1), Store.Header.ReportedAt);
        if (deleted) { var blob = Assert.Single(Images.Deletes); Assert.Equal(ImageCategory.ClaimEvidence, blob.Category); Assert.Equal("claim/image", blob.Key); }
        else Assert.Empty(Images.Deletes);
        Assert.Empty(Store.AddedEvidence); Assert.Empty(Store.SavedReasons); Assert.Empty(Store.EvidenceRequests); Tokens();
    }
    internal void EvidenceResult(ComplaintEvidenceResult result, ComplaintEvidence expected)
    {
        Assert.Equal(expected.Id, result.Id); Assert.Equal("evidence.png", result.FileName); Assert.Equal("image/png", result.ContentType);
        Assert.Equal("https://images.test/claim/image", result.Url); Assert.Equal(Now.AddHours(-1), result.UploadedAt); NoMutation();
    }
    public void Dispose() => cancellation.Dispose();
    private sealed class Clock : TimeProvider { public override DateTimeOffset GetUtcNow() => Now; }
}

internal sealed partial class ComplaintCaseStore : IComplaintStore
{
    internal ReceiptDiscrepancy? Header { get; set; }
    internal List<ComplaintResult> Results { get; } = [];
    internal List<ComplaintEvidence> Evidence { get; } = [];
    internal List<ComplaintEvidence> AddedEvidence { get; } = [];
    internal List<(Guid Complaint, Guid Evidence, Guid Actor, DateTimeOffset At)> Removals { get; } = [];
    internal List<(ComplaintReasonTree Tree, Guid Actor, DateTimeOffset At)> SavedReasons { get; } = [];
    internal List<(Guid Complaint, Guid Actor, string Reason, DateTimeOffset At)> EvidenceRequests { get; } = [];
    internal List<(string Method, object? Argument, CancellationToken Token)> Calls { get; } = [];
    internal ComplaintReasonTree SavedResult { get; set; } = new(3, [new("Shortage", "Missing cartons", "Complaint", "Shortage", true, [new("Replacement", "Send goods")])]);
    internal bool BlobReferenced { get; set; }
    internal Guid? LinkedOwner { get; set; }
    internal int MaximumImages { get; set; } = 5;
    internal int Transactions { get; private set; }
    internal string? FailingMethod { get; set; }
    internal Exception? Failure { get; set; }
    private void Call(string method, object? argument, CancellationToken ct)
    { Calls.Add((method, argument, ct)); ct.ThrowIfCancellationRequested(); if (method == FailingMethod &&
        (!FailureOccurrence.HasValue || Calls.Count(c => c.Method == method) == FailureOccurrence.Value)) throw Failure ?? new IOException("complaint store failed"); }
    internal int? FailureOccurrence;
    public Task<ReceiptDiscrepancy?> FindOwnedComplaintAsync(Guid id, Guid actor, CancellationToken ct)
    { Call(nameof(FindOwnedComplaintAsync), (id, actor), ct); return Task.FromResult(Header?.Id == id && (Header.ReportedByRetailerUserId == actor || LinkedOwner == actor) ? Header : null); }
    public Task<IReadOnlyCollection<ComplaintEvidence>> ListEvidenceAsync(Guid id, CancellationToken ct)
    { Call(nameof(ListEvidenceAsync), id, ct); return Task.FromResult<IReadOnlyCollection<ComplaintEvidence>>(Evidence.Where(e => e.ReceiptDiscrepancyId == id).OrderBy(e => e.UploadedAt).ToArray()); }
    public Task<string?> RemoveEvidenceAsync(Guid id, Guid evidence, Guid actor, DateTimeOffset now, CancellationToken ct)
    {
        Call(nameof(RemoveEvidenceAsync), (id, evidence, actor, now), ct); var row = Evidence.SingleOrDefault(e => e.ReceiptDiscrepancyId == id && e.Id == evidence);
        if (row is null) return Task.FromResult<string?>(null); Evidence.Remove(row); Removals.Add((id, evidence, actor, now)); return Task.FromResult<string?>(row.BlobKey);
    }
    public Task<bool> IsEvidenceBlobReferencedAsync(string blob, CancellationToken ct)
    { Call(nameof(IsEvidenceBlobReferencedAsync), blob, ct); return Task.FromResult(BlobReferenced || Evidence.Any(e => e.BlobKey == blob)); }
    public Task<int> MaxEvidenceImagesAsync(CancellationToken ct) { Call(nameof(MaxEvidenceImagesAsync), null, ct); return Task.FromResult(MaximumImages); }
    public Task AddEvidenceAsync(ComplaintEvidence evidence, CancellationToken ct)
    { Call(nameof(AddEvidenceAsync), evidence, ct); AddedEvidence.Add(evidence); Evidence.Add(evidence); return Task.CompletedTask; }
    public Task<ComplaintReasonTree> SaveReasonsAsync(ComplaintReasonTree tree, Guid actor, DateTimeOffset now, CancellationToken ct)
    { Call(nameof(SaveReasonsAsync), tree, ct); SavedReasons.Add((tree, actor, now)); return Task.FromResult(SavedResult); }
    public Task<IReadOnlyCollection<ComplaintResult>> ListAsync(Guid actor, string role, CancellationToken ct)
    {
        Call(nameof(ListAsync), (actor, role), ct);
        return Task.FromResult<IReadOnlyCollection<ComplaintResult>>(role != SystemRoles.Retailer || Header?.ReportedByRetailerUserId == actor ? Results.ToArray() : []);
    }
    public Task RequestEvidenceAsync(Guid id, Guid actor, string reason, DateTimeOffset now, CancellationToken ct)
    { Call(nameof(RequestEvidenceAsync), (id, actor, reason, now), ct); EvidenceRequests.Add((id, actor, reason, now)); return Task.CompletedTask; }
    public async Task ExecuteInTransactionAsync(Func<CancellationToken, Task> operation, CancellationToken ct)
    { Transactions++; Call(nameof(ExecuteInTransactionAsync), null, ct); await operation(ct); }
}

internal sealed class ComplaintCaseImages : IImageStorage
{
    public bool IsConfigured => true;
    internal List<(ImageCategory Category, string Key, CancellationToken Token)> Deletes { get; } = [];
    internal List<(ImageCategory Category, string Key)> Reads { get; } = [];
    internal Exception? DeleteFailure { get; set; }
    internal Exception? ReadFailure { get; set; }
    internal Exception? UploadFailure;
    internal List<(ImageCategory Category, string Name, string Type, long Size, CancellationToken Token)> Uploads { get; } = [];
    internal byte[]? UploadedBytes;
    public async Task<StoredImage> UploadAsync(ImageCategory category, ImageUpload upload, CancellationToken cancellationToken)
    {
        Uploads.Add((category, upload.FileName, upload.ContentType, upload.SizeBytes, cancellationToken));
        if (UploadFailure is not null) throw UploadFailure;
        using var bytes = new MemoryStream(); await upload.Content.CopyToAsync(bytes, cancellationToken); UploadedBytes = bytes.ToArray();
        return new("claim/uploaded", upload.FileName, upload.ContentType, upload.SizeBytes);
    }
    public Task DeleteAsync(ImageCategory category, string blobKey, CancellationToken cancellationToken)
    { Deletes.Add((category, blobKey, cancellationToken)); if (DeleteFailure is not null) throw DeleteFailure; return Task.CompletedTask; }
    public string GetReadUrl(ImageCategory category, string blobKey)
    { Reads.Add((category, blobKey)); if (ReadFailure is not null) throw ReadFailure; return "https://images.test/" + blobKey; }
}
