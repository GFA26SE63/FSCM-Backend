using System.Text.Json;
using FSCM.Application.Features.Promotions;
using FSCM.Domain.Entities;
using static FSCM.UnitTests.Promotions.PricingFixture;

namespace FSCM.UnitTests.Promotions;

internal sealed class BatchPromotionFixture : IDisposable
{
    internal static readonly Guid Actor = Guid.Parse("c6000000-0000-0000-0000-000000000001");
    internal static readonly Guid WarehouseId = Guid.Parse("c7000000-0000-0000-0000-000000000001");
    private readonly CancellationTokenSource cancellation = new();
    internal CancellationToken Token => cancellation.Token;
    internal BatchPromotionStore Store { get; } = new();
    internal PromotionService Service => new(Store, new Clock());
    internal BatchPromotionFixture()
    {
        Store.Batch = new Batch { Id = BatchId, ProductId = ProductId, WarehouseId = WarehouseId,
            BatchCode = "B-01", ExpirationDate = new DateOnly(2027, 1, 16), ProductionDate = new DateOnly(2027, 1, 6) };
    }
    internal static ApplyBatchDiscountData Input(decimal percent = 15m) =>
        new(percent, Now.AddDays(1).ToOffset(TimeSpan.FromHours(7)), Now.AddDays(3).ToOffset(TimeSpan.FromHours(7)));
    internal Task<BatchDiscountResult> Apply(ApplyBatchDiscountData? data = null) =>
        Service.ApplyBatchDiscountAsync(BatchId, data ?? Input(), Actor, Token);
    internal Task<IReadOnlyCollection<BatchDiscountSuggestionResult>> Suggest() =>
        Service.ListBatchSuggestionsAsync(WarehouseId, ProductId, Token);
    internal static readonly Guid AssignmentId = Guid.Parse("ca000000-0000-0000-0000-000000000001");
    internal BatchDiscountView SeedDiscount()
    {
        var promotion = new Promotion { Id = Guid.Parse("cb000000-0000-0000-0000-000000000001"), Code = "KM-OLD",
            Name = "Existing discount", PromotionType = "BatchDiscount", MinimumQuantity = 1m, DiscountPercent = 15m,
            StartAt = Now.AddHours(-1), EndAt = Now.AddDays(1), IsActive = true, CreatedByUserId = Actor,
            CreatedAt = Now.AddDays(-1), UpdatedAt = Now.AddHours(-1) };
        var assignment = new BatchPromotion { Id = AssignmentId, BatchId = BatchId, PromotionId = promotion.Id,
            IsActive = true, AssignedByUserId = Actor, AssignedAt = Now.AddDays(-1) };
        Store.Promotions.Add(promotion); Store.Assignments.Add(assignment);
        return new(assignment, promotion, Store.Batch!, new Warehouse { Id = WarehouseId, Code = "WH-01" }, Product().Product, 10m);
    }
    internal Task<BatchDiscountResult> Get() => Service.GetBatchDiscountAsync(AssignmentId, Token);
    internal Task<IReadOnlyCollection<BatchDiscountResult>> History(bool includeInactive = false) =>
        Service.ListBatchDiscountsAsync(WarehouseId, ProductId, includeInactive, Token);
    internal Task<BatchDiscountResult> Remove() => Service.RemoveBatchDiscountAsync(AssignmentId, Actor, Token);
    internal static void ReadResult(BatchDiscountResult result, BatchDiscountView view, bool active)
    {
        Assert.Equal(new BatchDiscountResult(view.Assignment.Id, BatchId, "B-01", WarehouseId, "WH-01", ProductId,
            "SKU-01", "Sữa", view.Batch.ExpirationDate, view.Promotion.Id, view.Promotion.Code, view.Promotion.DiscountPercent,
            view.Promotion.StartAt, view.Promotion.EndAt, active, Actor, view.Assignment.AssignedAt, view.Assignment.RemovedAt), result);
    }
    internal BatchDiscountCandidate Candidate(int remainingDays = 5, decimal available = 10m,
        string code = "B-01", decimal? current = null)
    {
        var batch = new Batch { Id = Guid.NewGuid(), WarehouseId = WarehouseId, ProductId = ProductId,
            BatchCode = code, ExpirationDate = new DateOnly(2027, 1, 11).AddDays(remainingDays) };
        batch.ProductionDate = batch.ExpirationDate.AddDays(-10);
        var product = Product().Product; product.ShelfLifeHours = 240;
        return new(batch, new Warehouse { Id = WarehouseId, Code = "WH-01", IsActive = true }, product, available, current);
    }
    internal async Task Error(Func<Task> act, string code, string message)
    {
        var error = await Assert.ThrowsAsync<PromotionOperationException>(act);
        Assert.Equal(code, error.Code); Assert.Equal(message, error.Message); NoWrites();
    }
    internal void NoWrites()
    {
        Assert.Equal(0, Store.PromotionAdds); Assert.Equal(0, Store.AssignmentAdds);
        Assert.Empty(Store.Audits); Assert.Equal(0, Store.Saves); Tokens();
    }
    internal void Tokens() => Assert.All(Store.Calls, c => Assert.Equal(Token, c.Token));
    internal void Applied(BatchDiscountResult result, decimal percent = 15m, DateTimeOffset? start = null)
    {
        var promotion = Assert.Single(Store.Promotions); var assignment = Assert.Single(Store.Assignments);
        Assert.NotEqual(Guid.Empty, promotion.Id); Assert.NotEqual(Guid.Empty, assignment.Id);
        Assert.Equal("KM-001", promotion.Code); Assert.Equal("Chiết khấu lô B-01", promotion.Name);
        Assert.Equal("BatchDiscount", promotion.PromotionType); Assert.Equal(1m, promotion.MinimumQuantity);
        Assert.Equal(percent, promotion.DiscountPercent); Assert.Equal(start ?? Now.AddDays(1), promotion.StartAt);
        Assert.Equal(Now.AddDays(3), promotion.EndAt); Assert.Equal(TimeSpan.Zero, promotion.StartAt.Offset); Assert.Equal(TimeSpan.Zero, promotion.EndAt.Offset);
        Assert.True(promotion.IsActive); Assert.Equal(Actor, promotion.CreatedByUserId);
        Assert.Equal(Now, promotion.CreatedAt); Assert.Equal(Now, promotion.UpdatedAt);
        Assert.Equal(BatchId, assignment.BatchId); Assert.Equal(promotion.Id, assignment.PromotionId);
        Assert.True(assignment.IsActive); Assert.Equal(Actor, assignment.AssignedByUserId); Assert.Equal(Now, assignment.AssignedAt); Assert.Null(assignment.RemovedAt);
        Assert.Equal(new BatchDiscountResult(assignment.Id, BatchId, "B-01", WarehouseId, "WH-01", ProductId,
            "SKU-01", "Sữa", Store.Batch!.ExpirationDate, promotion.Id, "KM-001", percent, start ?? Now.AddDays(1), Now.AddDays(3), true, Actor, Now, null), result);
        Assert.Equal(1, Store.Saves); var audit = Assert.Single(Store.Audits); Assert.NotEqual(Guid.Empty, audit.Id);
        Assert.Equal(Actor, audit.UserAccountId); Assert.Equal("BatchPromotion", audit.EntityName);
        Assert.Equal(assignment.Id, audit.EntityId); Assert.Equal("BatchDiscountApplied", audit.Action); Assert.Equal(Now, audit.CreatedAt); Assert.Null(audit.OldValues);
        using var json = JsonDocument.Parse(audit.NewValues!); Assert.Equal(BatchId, json.RootElement.GetProperty("BatchId").GetGuid());
        Assert.Equal("KM-001", json.RootElement.GetProperty("Code").GetString()); Assert.Equal(percent, json.RootElement.GetProperty("DiscountPercent").GetDecimal());
        Assert.Equal(start ?? Now.AddDays(1), json.RootElement.GetProperty("StartAt").GetDateTimeOffset());
        Assert.Equal(Now.AddDays(3), json.RootElement.GetProperty("EndAt").GetDateTimeOffset());
        var overlap = Assert.Single(Store.Calls.Where(c => c.Method == "HasOverlappingBatchDiscountAsync"));
        Assert.Equal((BatchId, start ?? Now.AddDays(1), Now.AddDays(3), (Guid?)null),
            Assert.IsType<(Guid, DateTimeOffset, DateTimeOffset, Guid?)>(overlap.Argument)); Tokens();
    }
    internal static void Suggested(BatchDiscountSuggestionResult result, BatchDiscountCandidate candidate,
        int days, decimal percent, decimal discount)
    {
        Assert.Equal(new BatchDiscountSuggestionResult(candidate.Batch.Id, candidate.Batch.BatchCode, WarehouseId,
            "WH-01", ProductId, "SKU-01", "Sữa", candidate.Batch.ExpirationDate, candidate.AvailableQuantity,
            days, percent, discount, candidate.CurrentDiscountPercent), result);
    }
    public void Dispose() => cancellation.Dispose();
    private sealed class Clock : TimeProvider { public override DateTimeOffset GetUtcNow() => Now; }
}

internal sealed partial class BatchPromotionStore : IPromotionStore
{
    internal Batch? Batch { get; set; }
    internal bool Overlap { get; set; }
    internal IReadOnlyCollection<BatchDiscountCandidate> Candidates { get; set; } = [];
    internal Exception? CandidateFailure { get; set; }
    internal Exception? ReadFailure { get; set; }
    internal Exception? ListFailure { get; set; }
    internal Exception? SaveFailure { get; set; }
    internal int FailOnRead { get; set; } = 1;
    internal List<(string Method, object? Argument, CancellationToken Token)> Calls { get; } = [];
    internal List<Promotion> Promotions { get; } = [];
    internal List<BatchPromotion> Assignments { get; } = [];
    internal List<AuditLog> Audits { get; } = [];
    internal int Saves { get; private set; }
    internal int PromotionAdds { get; private set; }
    internal int AssignmentAdds { get; private set; }
    public Task<Batch?> FindBatchAsync(Guid id, CancellationToken ct)
    { Calls.Add((nameof(FindBatchAsync), id, ct)); return Task.FromResult(Batch?.Id == id ? Batch : null); }
    public Task<bool> HasOverlappingBatchDiscountAsync(Guid id, DateTimeOffset start, DateTimeOffset end, Guid? exclude, CancellationToken ct)
    { Calls.Add((nameof(HasOverlappingBatchDiscountAsync), (id, start, end, exclude), ct)); return Task.FromResult(Overlap); }
    public Task<string> NextPromotionCodeAsync(CancellationToken ct)
    { Calls.Add((nameof(NextPromotionCodeAsync), null, ct)); return Task.FromResult("KM-001"); }
    public void AddPromotion(Promotion value) { Promotions.Add(value); PromotionAdds++; }
    public void AddBatchPromotion(BatchPromotion value) { Assignments.Add(value); AssignmentAdds++; }
    public void AddAuditLog(AuditLog value) => Audits.Add(value);
    public Task SaveChangesAsync(CancellationToken ct)
    { Calls.Add((nameof(SaveChangesAsync), null, ct)); Saves++; if (SaveFailure is not null) throw SaveFailure; return Task.CompletedTask; }
    public Task<BatchDiscountView?> FindBatchDiscountAsync(Guid id, CancellationToken ct)
    {
        Calls.Add((nameof(FindBatchDiscountAsync), id, ct));
        if (ReadFailure is not null && Calls.Count(c => c.Method == nameof(FindBatchDiscountAsync)) == FailOnRead) throw ReadFailure;
        var assignment = Assignments.SingleOrDefault(a => a.Id == id);
        return Task.FromResult(assignment is null ? null : View(assignment));
    }
    public Task<IReadOnlyCollection<BatchDiscountView>> ListBatchDiscountsAsync(Guid? warehouse, Guid? product, bool includeInactive, CancellationToken ct)
    { Calls.Add((nameof(ListBatchDiscountsAsync), (warehouse, product, includeInactive), ct)); if (ListFailure is not null) throw ListFailure; return Task.FromResult<IReadOnlyCollection<BatchDiscountView>>(Assignments.Select(View).Where(v => includeInactive || v.Assignment.IsActive && v.Promotion.IsActive).ToArray()); }
    private BatchDiscountView View(BatchPromotion assignment) => new(assignment, Promotions.Single(p => p.Id == assignment.PromotionId),
        Batch!, new Warehouse { Id = BatchPromotionFixture.WarehouseId, Code = "WH-01" }, PricingFixture.Product().Product, 10m);
    public Task<IReadOnlyCollection<BatchDiscountCandidate>> ListBatchDiscountCandidatesAsync(Guid? warehouse, Guid? product, CancellationToken ct)
    { Calls.Add((nameof(ListBatchDiscountCandidatesAsync), (warehouse, product), ct)); if (CandidateFailure is not null) throw CandidateFailure; return Task.FromResult(Candidates); }
}
