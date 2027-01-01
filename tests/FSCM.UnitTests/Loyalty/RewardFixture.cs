using FSCM.Application.Features.Loyalty;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.Loyalty;

internal sealed class RewardFixture : IDisposable
{
    internal static readonly Guid ProgramId = Guid.Parse("ba000000-0000-0000-0000-000000000001");
    internal static readonly Guid RewardId = Guid.Parse("bb000000-0000-0000-0000-000000000001");
    internal static readonly DateTimeOffset Now = new(2027, 1, 11, 3, 0, 0, TimeSpan.Zero);
    private readonly CancellationTokenSource cancellation = new();
    internal CancellationToken Token => cancellation.Token;
    internal RewardStoreSpy Store { get; } = new();
    internal RewardService Service => new(Store, new Clock());
    internal FSCM.UnitTests.Storage.FakeImageStorage Images { get; } = new();
    internal RewardService ImageService => new(Store, new Clock(), Images.ToUploadService());
    internal void Cancel() => cancellation.Cancel();
    internal static CreateRewardData Input() => new(ProgramId, "  Gift box  ", "  description  ", "  https://images/gift.png  ", " Gift ", 100, null, null, 5);
    internal static UpdateRewardData UpdateInput() => new("  Discount  ", "  revised  ", "  https://images/new.png  ", " Discount ", 200, 500m, 10m, 3);
    internal Task<RewardResult> Create(CreateRewardData? data = null) => Service.CreateAsync(data ?? Input(), Token);
    internal Task<RewardResult> Update(UpdateRewardData? data = null) => Service.UpdateAsync(RewardId, data ?? UpdateInput(), Token);
    internal LoyaltyReward Seed(bool active = false, int? quantity = 5)
    {
        var reward = new LoyaltyReward { Id = RewardId, LoyaltyProgramId = ProgramId, Code = "QUA-001", Name = "Original gift",
            Description = "original description", ImageUrl = "https://images/original.png", RewardType = "Gift", RequiredPoints = 100,
            AvailableQuantity = quantity, IsActive = active, CreatedAt = Now.AddDays(-3), UpdatedAt = Now.AddDays(-1) };
        Store.Rows.Add(reward); return reward;
    }
    internal void Projection(RewardResult result, LoyaltyReward reward)
    {
        Assert.Equal(reward.Id, result.Id); Assert.Equal(reward.LoyaltyProgramId, result.LoyaltyProgramId); Assert.Equal(reward.Code, result.Code);
        Assert.Equal(reward.Name, result.Name); Assert.Equal(reward.Description, result.Description); Assert.Equal(reward.ImageUrl, result.ImageReference);
        Assert.Equal(reward.ImageUrl, result.ImageUrl); Assert.Equal(reward.RewardType, result.RewardType); Assert.Equal(reward.RequiredPoints, result.RequiredPoints);
        Assert.Equal(reward.DiscountAmount, result.DiscountAmount); Assert.Equal(reward.DiscountPercent, result.DiscountPercent); Assert.Equal(reward.AvailableQuantity, result.AvailableQuantity);
        Assert.Equal(reward.IsActive, result.IsActive); Assert.Equal(reward.CreatedAt, result.CreatedAt); Assert.Equal(reward.UpdatedAt, result.UpdatedAt);
    }
    internal void Created(RewardResult result, string name = "Gift box", int points = 100, decimal? amount = null, decimal? percent = null,
        int? quantity = 5, string? description = "description", string? image = "https://images/gift.png", string type = "Gift")
    {
        var reward = Assert.Single(Store.Added); Assert.NotEqual(Guid.Empty, reward.Id); Assert.Equal(ProgramId, reward.LoyaltyProgramId);
        Assert.Equal("QUA-002", reward.Code); Assert.Equal(name, reward.Name); Assert.Equal(points, reward.RequiredPoints); Assert.Equal(amount, reward.DiscountAmount);
        Assert.Equal(percent, reward.DiscountPercent); Assert.Equal(quantity, reward.AvailableQuantity); Assert.Equal(description, reward.Description);
        Assert.Equal(image, reward.ImageUrl); Assert.Equal(type, reward.RewardType); Assert.False(reward.IsActive); Assert.Equal(Now, reward.CreatedAt); Assert.Equal(Now, reward.UpdatedAt);
        Assert.Equal(1, Store.Saves); Assert.Equal(new[] { "FindProgramAsync", "NextCodeAsync", "SaveChangesAsync" }, Store.Calls.Select(c => c.Method));
        Projection(result, reward); Tokens();
    }
    internal void Updated(RewardResult result, LoyaltyReward reward, string name = "Discount", int points = 200,
        decimal? amount = 500m, decimal? percent = 10m, int? quantity = 3, string? description = "revised", string? image = "https://images/new.png")
    {
        Assert.Equal(RewardId, reward.Id); Assert.Equal(ProgramId, reward.LoyaltyProgramId); Assert.Equal("QUA-001", reward.Code);
        Assert.Equal(name, reward.Name); Assert.Equal(points, reward.RequiredPoints); Assert.Equal(amount, reward.DiscountAmount); Assert.Equal(percent, reward.DiscountPercent);
        Assert.Equal(quantity, reward.AvailableQuantity); Assert.Equal(description, reward.Description); Assert.Equal(image, reward.ImageUrl); Assert.Equal("Discount", reward.RewardType);
        Assert.Equal(Now.AddDays(-3), reward.CreatedAt); Assert.Equal(Now, reward.UpdatedAt); Assert.True(reward.IsActive);
        Assert.Empty(Store.Added); Assert.Equal(1, Store.Saves); Projection(result, reward); Tokens();
    }
    internal void Unchanged(LoyaltyReward reward, bool active = false, int? quantity = 5)
    {
        Assert.Equal("Original gift", reward.Name); Assert.Equal("original description", reward.Description); Assert.Equal("https://images/original.png", reward.ImageUrl);
        Assert.Equal("Gift", reward.RewardType); Assert.Equal(100, reward.RequiredPoints); Assert.Null(reward.DiscountAmount); Assert.Null(reward.DiscountPercent);
        Assert.Equal(quantity, reward.AvailableQuantity); Assert.Equal(active, reward.IsActive); Assert.Equal(Now.AddDays(-3), reward.CreatedAt); Assert.Equal(Now.AddDays(-1), reward.UpdatedAt);
    }
    internal async Task Error(Func<Task> act, string code, string message)
    { var error = await Assert.ThrowsAsync<LoyaltyOperationException>(act); Assert.Equal(code, error.Code); Assert.Equal(message, error.Message); NoWrites(); }
    internal void NoWrites() { Assert.Empty(Store.Added); Assert.Equal(0, Store.Saves); Tokens(); }
    internal void Tokens() => Assert.All(Store.Calls, c => Assert.Equal(Token, c.Token));
    public void Dispose() => cancellation.Dispose();
    private sealed class Clock : TimeProvider { public override DateTimeOffset GetUtcNow() => Now; }
}

internal sealed class RewardStoreSpy : IRewardStore
{
    internal List<LoyaltyReward> Rows { get; } = [];
    internal List<LoyaltyReward> Added { get; } = [];
    internal bool HasProgram { get; set; } = true;
    internal Exception? ReadFailure { get; set; }
    internal Exception? SaveFailure { get; set; }
    internal Exception? CodeFailure { get; set; }
    internal Exception? ProgramFailure { get; set; }
    internal List<(string Method, object? Argument, CancellationToken Token)> Calls { get; } = [];
    internal int Saves { get; private set; }
    public Task<LoyaltyReward?> FindAsync(Guid id, CancellationToken ct)
    { Calls.Add((nameof(FindAsync), id, ct)); if (ReadFailure is not null) throw ReadFailure; ct.ThrowIfCancellationRequested(); return Task.FromResult(Rows.SingleOrDefault(r => r.Id == id)); }
    public Task<IReadOnlyCollection<LoyaltyReward>> ListAsync(Guid? programId, bool includeInactive, CancellationToken ct)
    { Calls.Add((nameof(ListAsync), (programId, includeInactive), ct)); if (ReadFailure is not null) throw ReadFailure; return Task.FromResult<IReadOnlyCollection<LoyaltyReward>>(Rows.Where(r => (!programId.HasValue || r.LoyaltyProgramId == programId) && (includeInactive || r.IsActive)).ToArray()); }
    public Task<LoyaltyProgram?> FindProgramAsync(Guid id, CancellationToken ct)
    { Calls.Add((nameof(FindProgramAsync), id, ct)); if (ProgramFailure is not null) throw ProgramFailure; return Task.FromResult<LoyaltyProgram?>(HasProgram && id == RewardFixture.ProgramId ? new() { Id = id, Code = "LP-001", Name = "Program" } : null); }
    public Task<string> NextCodeAsync(CancellationToken ct)
    { Calls.Add((nameof(NextCodeAsync), null, ct)); if (CodeFailure is not null) throw CodeFailure; return Task.FromResult("QUA-002"); }
    public void Add(LoyaltyReward reward) { Rows.Add(reward); Added.Add(reward); }
    public Task SaveChangesAsync(CancellationToken ct)
    { Calls.Add((nameof(SaveChangesAsync), null, ct)); Saves++; if (SaveFailure is not null) throw SaveFailure; return Task.CompletedTask; }
}
