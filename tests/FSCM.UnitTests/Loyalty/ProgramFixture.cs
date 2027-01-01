using FSCM.Application.Features.Loyalty;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.Loyalty;

internal sealed class ProgramFixture : IDisposable
{
    internal static readonly DateTimeOffset Now = new(2027, 1, 10, 3, 0, 0, TimeSpan.Zero);
    internal static readonly Guid Id = Guid.Parse("61000000-0000-0000-0000-000000000001");
    internal static readonly Guid Retailer = Guid.Parse("62000000-0000-0000-0000-000000000001");
    internal static readonly Guid OtherRetailer = Guid.Parse("62000000-0000-0000-0000-000000000002");
    internal static readonly Guid Actor = Guid.Parse("63000000-0000-0000-0000-000000000001");
    private readonly CancellationTokenSource cancellation = new();
    internal CancellationToken Token => cancellation.Token;
    internal void Cancel() => cancellation.Cancel();
    internal ProgramStore Store { get; } = new();
    internal LoyaltyService Service => new(Store, new Clock());
    internal LoyaltyProgram Existing => Store.Programs[Id];
    internal ProgramFixture()
    {
        Store.Programs[Id] = new() { Id = Id, Code = "LP-EXISTING", Name = "Chương trình cũ", Description = "Cũ",
            SpendAmountPerPoint = 100m, MinimumRedeemPoints = 5, StartAt = Now.AddDays(-5), EndAt = Now.AddDays(30),
            IsActive = true, CreatedByUserId = Actor, CreatedAt = Now.AddDays(-10), UpdatedAt = Now.AddDays(-2) };
        Store.Audiences[Id] = [Retailer];
    }
    internal CreateLoyaltyProgramData CreateData() => new("  Thành viên mới  ", "  Mô tả  ", 100.25m, 10,
        Now.AddDays(1), Now.AddDays(30), Now.AddDays(60), [Retailer]);
    internal UpdateLoyaltyProgramData UpdateData() => new("  Thành viên mới  ", "  Mô tả  ", 50m, 10,
        Existing.StartAt, Existing.EndAt, Now.AddDays(60), [Retailer]);
    internal Task<LoyaltyProgramResult> Create(CreateLoyaltyProgramData? data = null) => Service.CreateAsync(data ?? CreateData(), Actor, Token);
    internal Task<LoyaltyProgramResult> Update(UpdateLoyaltyProgramData? data = null) => Service.UpdateAsync(Id, data ?? UpdateData(), Token);
    internal Task<LoyaltyProgramResult> Activate() => Service.ActivateAsync(Id, Token);
    internal Task<LoyaltyProgramResult> Deactivate() => Service.DeactivateAsync(Id, Token);
    internal async Task Error(Func<Task<LoyaltyProgramResult>> action, string code, string message)
    {
        var error = await Assert.ThrowsAsync<LoyaltyOperationException>(action);
        Assert.Equal(code, error.Code); Assert.Equal(message, error.Message);
        NoWrites();
    }
    internal void NoWrites()
    {
        Assert.Empty(Store.Added); Assert.Empty(Store.AddedLinks); Assert.Empty(Store.Removed);
        Assert.Equal(0, Store.Saves); Assert.Equal(0, Store.Codes);
    }
    internal void Tokens() => Assert.All(Store.Tokens, value => Assert.Equal(Token, value));
    internal void Created(LoyaltyProgramResult result)
    {
        var entity = Assert.Single(Store.Added); Assert.NotEqual(Guid.Empty, result.Id); Assert.Equal(entity.Id, result.Id);
        Assert.Equal("LP-NEW", result.Code); Assert.False(result.IsActive); Assert.False(entity.IsActive);
        Assert.Equal(Actor, result.CreatedByUserId); Assert.Equal(Now, result.CreatedAt); Assert.Equal(Now, result.UpdatedAt);
        Assert.Equal(Actor, entity.CreatedByUserId); Assert.Equal(Now, entity.CreatedAt); Assert.Equal(Now, entity.UpdatedAt);
        Assert.Equal(1, Store.Codes); Assert.Equal(1, Store.Saves); Assert.Empty(Store.Removed);
        Assert.All(Store.AddedLinks, link => { Assert.NotEqual(Guid.Empty, link.Id); Assert.Equal(entity.Id, link.LoyaltyProgramId); });
        Assert.Equal(Store.AddedLinks.Select(link => link.RetailerId), result.RetailerIds);
    }
    internal void Updated(LoyaltyProgramResult result)
    {
        Assert.Equal(Id, result.Id); Assert.Equal("LP-EXISTING", result.Code); Assert.True(result.IsActive);
        Assert.Equal(Actor, result.CreatedByUserId); Assert.Equal(Now.AddDays(-10), result.CreatedAt);
        Assert.Equal(Now, result.UpdatedAt); Assert.Equal(1, Store.Saves); Assert.Equal(0, Store.Codes); Assert.Empty(Store.Added);
        var removed = Assert.Single(Store.Removed); Assert.Equal(Id, removed.Program); Assert.Equal(new[] { Retailer }, removed.Retailers);
        Assert.All(Store.AddedLinks, link => { Assert.Equal(Id, link.LoyaltyProgramId); Assert.NotEqual(Guid.Empty, link.Id); });
    }
    public void Dispose() => cancellation.Dispose();
    private sealed class Clock : TimeProvider { public override DateTimeOffset GetUtcNow() => Now; }
}

internal sealed class ProgramStore : ILoyaltyStore
{
    internal Dictionary<Guid, LoyaltyProgram> Programs { get; } = [];
    internal Dictionary<Guid, Guid[]> Audiences { get; } = [];
    internal List<LoyaltyProgram> Added { get; } = [];
    internal List<LoyaltyProgramRetailer> AddedLinks { get; } = [];
    internal List<(Guid Program, Guid[] Retailers)> Removed { get; } = [];
    internal List<CancellationToken> Tokens { get; } = [];
    internal List<Guid[]> ExistenceQueries { get; } = [];
    internal List<Guid> AudienceQueries { get; } = [];
    internal List<Guid> Finds { get; } = [];
    internal List<bool> Lists { get; } = [];
    internal Guid[]? ExistingIdsOverride { get; set; }
    internal Exception? FindFailure { get; set; }
    internal Exception? ListFailure { get; set; }
    internal Exception? CodeFailure { get; set; }
    internal Exception? SaveFailure { get; set; }
    internal Func<Guid, Task<IReadOnlyCollection<Guid>>>? AudienceReader { get; set; }
    internal int Codes { get; private set; }
    internal int Saves { get; private set; }
    public Task<IReadOnlyCollection<LoyaltyProgram>> ListProgramsAsync(bool includeInactive, CancellationToken cancellationToken)
    {
        Tokens.Add(cancellationToken); Lists.Add(includeInactive);
        cancellationToken.ThrowIfCancellationRequested();
        if (ListFailure is not null) throw ListFailure;
        return Task.FromResult<IReadOnlyCollection<LoyaltyProgram>>(Programs.Values.Where(p => includeInactive || p.IsActive).ToArray());
    }
    public Task<LoyaltyProgram?> FindProgramAsync(Guid id, CancellationToken cancellationToken)
    {
        Tokens.Add(cancellationToken); Finds.Add(id); cancellationToken.ThrowIfCancellationRequested(); if (FindFailure is not null) throw FindFailure;
        return Task.FromResult(Programs.GetValueOrDefault(id));
    }
    public Task<string> NextProgramCodeAsync(CancellationToken cancellationToken)
    {
        Tokens.Add(cancellationToken); Codes++; if (CodeFailure is not null) throw CodeFailure;
        return Task.FromResult("LP-NEW");
    }
    public Task<IReadOnlyCollection<Guid>> ListProgramRetailerIdsAsync(Guid programId, CancellationToken cancellationToken)
    {
        Tokens.Add(cancellationToken); AudienceQueries.Add(programId);
        return AudienceReader?.Invoke(programId) ?? Task.FromResult<IReadOnlyCollection<Guid>>(Audiences.GetValueOrDefault(programId) ?? []);
    }
    public Task<IReadOnlyCollection<Guid>> FindExistingRetailerIdsAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
    {
        Tokens.Add(cancellationToken); ExistenceQueries.Add(ids.ToArray());
        return Task.FromResult<IReadOnlyCollection<Guid>>(ExistingIdsOverride ?? ids.ToArray());
    }
    public void AddProgram(LoyaltyProgram program) { Added.Add(program); Programs.Add(program.Id, program); }
    public void AddProgramRetailers(IEnumerable<LoyaltyProgramRetailer> links)
    {
        foreach (var link in links) { AddedLinks.Add(link); Audiences[link.LoyaltyProgramId] =
            (Audiences.GetValueOrDefault(link.LoyaltyProgramId) ?? []).Append(link.RetailerId).ToArray(); }
    }
    public void RemoveProgramRetailers(IEnumerable<Guid> retailerIds, Guid programId)
    {
        var ids = retailerIds.ToArray(); Removed.Add((programId, ids));
        Audiences[programId] = (Audiences.GetValueOrDefault(programId) ?? []).Except(ids).ToArray();
    }
    public Task SaveChangesAsync(CancellationToken cancellationToken)
    {
        Tokens.Add(cancellationToken); Saves++; if (SaveFailure is not null) throw SaveFailure;
        return Task.CompletedTask;
    }
}
