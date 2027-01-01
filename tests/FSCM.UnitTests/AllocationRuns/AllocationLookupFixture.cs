using FSCM.Application.Features.AllocationRuns;
using FSCM.Domain.Entities;
namespace FSCM.UnitTests.AllocationRuns;

internal sealed class AllocationLookupFixture : IDisposable
{
    internal static readonly Guid OrderId = Guid.Parse("db100000-0000-0000-0000-000000000001");
    internal static readonly Guid LineId = Guid.Parse("db100000-0000-0000-0000-000000000002");
    internal static readonly Guid ProductId = Guid.Parse("db100000-0000-0000-0000-000000000003");
    internal static readonly Guid BatchId = Guid.Parse("db100000-0000-0000-0000-000000000004");
    internal static readonly Guid WarehouseId = Guid.Parse("db100000-0000-0000-0000-000000000005");
    internal static readonly DateTimeOffset At = new(2027, 1, 11, 3, 0, 0, TimeSpan.Zero);
    internal readonly CancellationTokenSource Cancellation = new();
    internal CancellationToken Token => Cancellation.Token;
    internal readonly AllocationPlanStore Store = new();
    internal readonly AllocationRun Run = new() { Id = AllocationRunReadFixture.Id, RunCode = "ALT-01", BusinessDate = new(2027, 1, 11), CutoffAt = At.AddHours(-1), Status = "Succeeded" };
    internal readonly AllocationPlanVersion Version = new() { Id = Guid.Parse("db100000-0000-0000-0000-000000000006"), VersionNumber = 2, Status = "Approved", PricedAt = At, ApprovedAt = At.AddMinutes(1), UpdatedAt = At.AddMinutes(2) };
    internal readonly AllocationRunOrder Order = new() { Id = Guid.Parse("db100000-0000-0000-0000-000000000007"), SalesOrderId = OrderId, OrderCodeSnapshot = "DH-01", Status = "Fulfilled" };
    internal readonly List<AllocationRunLine> Lines = [];
    internal readonly List<OrderPricePartView> Parts = [];
    internal readonly List<AllocationLineTrace> Traces = [];
    internal readonly List<AllocationLineTraceView> TraceLines = [];
    internal AllocationLookupFixture()
    {
        Version.AllocationRunId = Run.Id; Order.AllocationRunId = Run.Id;
        AddLine(1, 2); Publish(); Store.LineOrderId = OrderId;
    }
    internal AllocationRunLine AddLine(int number, decimal quantity, decimal unit = 90, decimal discount = 10)
    {
        var line = new AllocationRunLine { Id = number == 1 ? LineId : Guid.NewGuid(), AllocationRunOrderId = Order.Id,
            SalesOrderLineId = Guid.NewGuid(), ProductId = ProductId, SkuSnapshot = "SKU-" + number,
            LineNumber = number, OrderedQuantity = quantity, AllocatedQuantity = quantity,
            TotalShelfLifeHours = 240, EffectiveMlorRatio = .25m, MlorSource = "RetailerProduct", ListUnitPrice = 100, BaseNetUnitPrice = unit };
        Lines.Add(line); Parts.Add(new(Price(line, quantity, unit, discount), "B-01"));
        var trace = new AllocationLineTrace { Id = Guid.NewGuid(), AllocationPlanVersionId = Version.Id, AllocationRunId = Run.Id, AllocationRunLineId = line.Id, Outcome = "Allocated",
            OrderedQuantity = quantity, DrawnQuantity = quantity, ShortageQuantity = 0, RequiredShelfLifeHours = 60,
            ShelfLifeWeight = .5m, DistanceWeight = .3m, CoverageWeight = .2m, MaximumDistanceMeters = 20000, Note = "Frozen decision" };
        Traces.Add(trace); TraceLines.Add(new(trace, line, [], [])); return line;
    }
    internal AllocationPlanPrice Price(AllocationRunLine line, decimal quantity, decimal unit = 90, decimal discount = 10) => new()
    {
        Id = Guid.NewGuid(), AllocationPlanVersionId = Version.Id, AllocationRunLineId = line.Id,
        BatchId = BatchId, WarehouseId = WarehouseId, Quantity = quantity, ListUnitPrice = 100, BaseNetUnitPrice = unit,
        PricedAt = At, BatchExpiresAt = At.AddDays(9), TotalShelfLifeHours = 240, RemainingShelfLifePercent = 90,
        ShelfLifeDiscountTierId = Guid.Parse("db100000-0000-0000-0000-000000000008"), DiscountType = "FixedPerUnit",
        DiscountValue = discount, ShelfLifeDiscountPerUnit = discount, FinalNetUnitPrice = unit - discount,
        Amount = (unit - discount) * quantity, DiscountTableVersion = 3, Explanation = "Stored price"
    };
    internal void Publish()
    {
        Store.PriceView = new("DH-01", Run.Id, Run.RunCode, Version, Lines.Select(l => new OrderPriceLineView(l)).ToArray(), Parts.ToArray());
        Store.RunResultView = new(Order, Run, Version, Lines.ToArray(), Traces.ToArray(), Parts.Select(p => p.Price).ToArray());
        Store.TraceView = new("DH-01", Run.Id, Run.RunCode, Version, TraceLines.ToArray());
    }
    internal Task<OrderPriceResult> Prices() => new AllocationPriceLookupService(Store).GetByOrderAsync(OrderId, Token);
    internal Task<OrderPriceLineResult> Line(Guid? id = null) => new AllocationPriceLookupService(Store).GetByOrderLineAsync(id ?? Lines[0].SalesOrderLineId, Token);
    internal Task<OrderRunResult> Result() => new AllocationRunResultService(Store).GetByOrderAsync(OrderId, Token);
    internal Task<OrderTraceDetailResult> Trace() => new AllocationTraceService(Store).GetByOrderAsync(OrderId, Token);
    internal void ReadOnly(params string[] calls)
    { Assert.Equal(calls, Store.Calls); Assert.All(Store.Tokens, ct => Assert.Equal(Token, ct)); Assert.Equal(0, Store.Saves); Assert.Equal(0, Store.Clears); }
    internal static async Task Error(Func<Task> action, string code, string message)
    { var error = await Assert.ThrowsAsync<AllocationRunOperationException>(action); Assert.Equal(code, error.Code); Assert.Equal(message, error.Message); }
    public void Dispose() => Cancellation.Dispose();
}

internal sealed partial class AllocationPlanStore
{
    internal OrderPriceView? PriceView;
    internal OrderRunResultView? RunResultView;
    internal AllocationOrderTraceView? TraceView;
    internal Guid? LineOrderId;
    internal readonly List<(string Method, Guid Id)> LookupIds = [];
    public Task<OrderPriceView?> FindOrderPriceAsync(Guid id, CancellationToken ct)
    { LookupIds.Add((nameof(FindOrderPriceAsync), id)); Read(nameof(FindOrderPriceAsync), ct); return Task.FromResult(PriceView); }
    public Task<OrderRunResultView?> FindOrderRunResultAsync(Guid id, CancellationToken ct)
    { LookupIds.Add((nameof(FindOrderRunResultAsync), id)); Read(nameof(FindOrderRunResultAsync), ct); return Task.FromResult(RunResultView); }
    public Task<AllocationOrderTraceView?> FindOrderTraceAsync(Guid id, CancellationToken ct)
    { LookupIds.Add((nameof(FindOrderTraceAsync), id)); Read(nameof(FindOrderTraceAsync), ct); return Task.FromResult(TraceView); }
    public Task<Guid?> FindOrderIdForLineAsync(Guid id, CancellationToken ct)
    { LookupIds.Add((nameof(FindOrderIdForLineAsync), id)); Read(nameof(FindOrderIdForLineAsync), ct); return Task.FromResult(LineOrderId); }
}
