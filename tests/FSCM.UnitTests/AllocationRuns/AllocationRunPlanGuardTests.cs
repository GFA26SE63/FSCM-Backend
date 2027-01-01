using FSCM.Application.Features.AllocationRuns;
using FSCM.Application.Features.ShelfLifeDiscounts;
using FSCM.Application.Features.DeliveryEta;
using FSCM.Domain.Allocation;
using FSCM.Domain.Entities;
using static FSCM.UnitTests.AllocationRuns.AllocationRunReadFixture;
namespace FSCM.UnitTests.AllocationRuns;

// Store writes are captured at the Application boundary; EF model compatibility is not asserted here.
[Trait("ProductionMethod", "AllocationRunService.PlanAsync(Guid runId, CancellationToken cancellationToken)")]
public sealed class AllocationRunPlanGuardTests
{
    private sealed class Fixture : IDisposable
    {
        internal readonly AllocationPlanStore Store = new();
        internal readonly CancellationTokenSource Cancellation = new();
        internal readonly Clock Time = new();
        internal DeliveryEtaService? Eta;
        internal readonly AllocationPricingGuardTests.UnusedPricingDiscountStore Discounts = new();
        internal readonly AllocationRun Run = new() { Id = Id, RunCode = "ALT-DH-0000000001-01", Status = "Processing", Version = 4, UpdatedAt = At.AddMinutes(-1) };
        internal readonly AllocationRunOrder Order = AllocationRunReadFixture.Order(1, "DH-01");
        internal readonly AllocationRunLine Line;
        internal AllocationRunService Service => new(Store, new AllocationPlanner(new AllocationEngine(new AllocationWeights(.5m, .3m, .2m, 20000))),
            new AllocationPricingService(new ShelfLifeDiscountService(Discounts, Time)), Eta!, Time);
        internal Fixture()
        {
            Line = AllocationRunReadFixture.Line(Order.Id, 1, "SKU-A"); Line.OrderedQuantity = 2; Line.AllocatedQuantity = 0;
            Store.View = Store.Tracked = new(Run, [Order], [Line], []);
        }
        internal async Task<AllocationPricing> Plan()
        {
            try { return await Service.PlanAsync(Id, Cancellation.Token); }
            finally { Assert.All(Store.Tokens, token => Assert.Equal(Cancellation.Token, token)); }
        }
        internal void ShortageSaved(int version)
        {
            Assert.Equal("Succeeded", Run.Status); Assert.Equal(5, Run.Version); Assert.Equal(At, Run.CompletedAt); Assert.Equal(At, Run.UpdatedAt);
            Assert.Equal("Short", Order.Status); Assert.Equal("Dòng 1 (SKU-A) thiếu 2 trên 2.", Order.ShortageReason);
            Assert.Equal(0m, Line.AllocatedQuantity); Assert.Equal(1, Store.Saves); Assert.Equal(1, Store.Clears);
            var created = Assert.Single(Store.Versions); Assert.NotEqual(Guid.Empty, created.Id);
            Assert.Equal(Id, created.AllocationRunId); Assert.Equal(version, created.VersionNumber);
            Assert.Equal("AwaitingApproval", created.Status); Assert.Equal(0, created.FulfilledOrderCount); Assert.Equal(1, created.ShortOrderCount);
            Assert.Equal(0m, created.TotalFinalAmount); Assert.Equal(At, created.PricedAt); Assert.Equal(0, created.Version);
            Assert.Empty(Store.Prices); Assert.Empty(Store.Allocations); Assert.Empty(Store.Scores);
            var trace = Assert.Single(Store.Traces); Assert.Equal(Line.Id, trace.AllocationRunLineId);
            Assert.Equal(created.Id, trace.AllocationPlanVersionId); Assert.Equal("Short", trace.Outcome);
            Assert.Equal(2m, trace.OrderedQuantity); Assert.Equal(0m, trace.DrawnQuantity); Assert.Equal(2m, trace.ShortageQuantity);
            Assert.Equal(60m, trace.RequiredShelfLifeHours);
            Assert.Equal("ClearTracking", Store.Calls[^1]);
        }
        internal void Unchanged()
        { Assert.Equal(4, Run.Version); Assert.Equal(At.AddMinutes(-1), Run.UpdatedAt); Assert.Equal(0, Store.Saves); Assert.Equal(0, Store.Clears); Assert.Empty(Store.Versions); Assert.Empty(Store.Prices); Assert.Empty(Store.Traces); }
        public void Dispose() => Cancellation.Dispose();
    }
    private sealed class Clock : TimeProvider { internal int Calls; public override DateTimeOffset GetUtcNow() { Calls++; return At; } }

    [Fact, Trait("CaseId", "RUN-PLAN-GUARD-01"), Trait("Classification", "A")]
    public async Task Missing_run_is_rejected_before_stock_and_clock_reads()
    {
        using var f = new Fixture(); f.Store.View = null;
        var error = await Assert.ThrowsAsync<AllocationRunOperationException>(() => f.Plan());
        Assert.Equal("not_found", error.Code); Assert.Equal("Allocation run was not found.", error.Message);
        Assert.Equal(["FindViewAsync"], f.Store.Calls); Assert.Equal(0, f.Time.Calls); f.Unchanged();
    }
    [Fact, Trait("CaseId", "RUN-PLAN-GUARD-02"), Trait("Classification", "A")]
    public async Task Succeeded_run_cannot_be_planned_again()
    {
        using var f = new Fixture(); f.Run.Status = "Succeeded";
        var error = await Assert.ThrowsAsync<AllocationRunOperationException>(() => f.Plan());
        Assert.Equal("conflict", error.Code); Assert.Equal("Run ALT-DH-0000000001-01 is Succeeded; only a snapshotted run can be planned.", error.Message);
        Assert.Equal(["FindViewAsync"], f.Store.Calls); Assert.Equal(0, f.Time.Calls); f.Unchanged();
    }
    [Fact, Trait("CaseId", "RUN-PLAN-GUARD-03"), Trait("Classification", "A")]
    public async Task Snapshot_read_failure_propagates_before_stock_or_clock_reads()
    {
        using var f = new Fixture(); f.Store.FailOn = "FindViewAsync";
        Assert.Same(f.Store.Failure, await Assert.ThrowsAsync<IOException>(() => f.Plan()));
        Assert.Equal(["FindViewAsync"], f.Store.Calls); Assert.Equal(0, f.Time.Calls); f.Unchanged();
    }
    [Fact, Trait("CaseId", "RUN-PLAN-GUARD-04"), Trait("Classification", "A")]
    public async Task Stock_pool_read_failure_prevents_planning_and_persistence()
    {
        using var f = new Fixture(); f.Store.FailOn = "ListPlannerBatchesAsync";
        Assert.Same(f.Store.Failure, await Assert.ThrowsAsync<IOException>(() => f.Plan()));
        Assert.Equal(["FindViewAsync", "ListPlannerBatchesAsync"], f.Store.Calls); Assert.Equal(1, f.Time.Calls); f.Unchanged();
    }
    [Fact, Trait("CaseId", "RUN-PLAN-05"), Trait("Classification", "N")]
    public async Task Unfulfilled_order_persists_shortage_trace_and_the_next_plan_version()
    {
        using var f = new Fixture(); f.Store.MaximumVersion = 1;
        var result = await f.Plan(); Assert.Equal(At, result.PricedAt); Assert.Empty(result.Orders);
        f.ShortageSaved(2); Assert.Empty(f.Store.Candidates);
    }
    [Fact, Trait("CaseId", "RUN-PLAN-06"), Trait("Classification", "N")]
    public async Task Replanning_supersedes_the_live_proposal_without_editing_its_prices()
    {
        using var f = new Fixture(); f.Store.MaximumVersion = 3;
        f.Store.Live = new AllocationPlanVersion { Id = Guid.NewGuid(), AllocationRunId = Id, VersionNumber = 3, Version = 2, Status = "AwaitingApproval", TotalFinalAmount = 123 };
        await f.Plan(); f.ShortageSaved(4);
        Assert.Equal("Superseded", f.Store.Live.Status); Assert.Equal(3, f.Store.Live.Version);
        Assert.Equal(At, f.Store.Live.UpdatedAt); Assert.Equal(123m, f.Store.Live.TotalFinalAmount);
    }
    [Fact, Trait("CaseId", "RUN-PLAN-07"), Trait("Classification", "N")]
    public async Task Reachable_stock_is_allocated_priced_and_persisted_with_the_remaining_pool()
    {
        using var f = new Fixture(); using var eta = new FSCM.UnitTests.DeliveryEta.EtaCaseFixture();
        using var transit = new FSCM.UnitTests.TransitTables.TransitFixture(); transit.Seed(); eta.Transit = transit.Store;
        eta.Store.Distance!.CalculatedAt = At.AddDays(-1); eta.Store.Distance.ExpiresAt = At.AddDays(1); f.Eta = eta.WithClock(f.Time);
        var warehouse = FSCM.UnitTests.DeliveryEta.EtaCaseFixture.Warehouse;
        var retailer = FSCM.UnitTests.DeliveryEta.EtaCaseFixture.Retailer; f.Order.RetailerId = retailer;
        var batch = Guid.NewGuid(); var expires = new DateTimeOffset(2027, 1, 20, 17, 0, 0, TimeSpan.Zero);
        f.Store.Batches = [new(batch, "B-01", warehouse, "WH-01", f.Line.ProductId, expires, 2)];
        f.Store.Distances = new Dictionary<(Guid, Guid), decimal> { [(warehouse, retailer)] = 1000 };
        f.Store.Expiry = new Dictionary<Guid, DateTimeOffset> { [batch] = expires };
        f.Store.Categories = new Dictionary<Guid, Guid> { [f.Line.ProductId] = Actor };
        var pool = new AllocationRunStock { Id = Guid.NewGuid(), AllocationRunId = Id, BatchId = batch, WarehouseId = warehouse,
            ProductId = f.Line.ProductId, ExpirationDate = new(2027, 1, 20), SnapshotQuantity = 2, RemainingQuantity = 2, InventoryVersion = 1 };
        f.Store.View = f.Store.Tracked = new(f.Run, [f.Order], [f.Line], [pool]);
        var result = await f.Plan(); var priced = Assert.Single(result.Orders);
        Assert.Equal(180m, priced.BaseAmount); Assert.Equal(0m, priced.ShelfLifeDiscountAmount); Assert.Equal(180m, priced.FinalAmount);
        var part = Assert.Single(priced.Parts); Assert.Equal(batch, part.BatchId); Assert.Equal(2m, part.Quantity);
        Assert.Equal(95.83m, part.RemainingPercent); Assert.Equal(90m, part.FinalNetUnitPrice); Assert.Equal(180m, part.Amount);
        Assert.Equal("Fulfilled", f.Order.Status); Assert.Null(f.Order.ShortageReason); Assert.Equal(2m, f.Line.AllocatedQuantity); Assert.Equal(0m, pool.RemainingQuantity);
        var version = Assert.Single(f.Store.Versions); Assert.Equal(1, version.FulfilledOrderCount); Assert.Equal(0, version.ShortOrderCount); Assert.Equal(180m, version.TotalFinalAmount);
        var allocation = Assert.Single(f.Store.Allocations); Assert.Equal(batch, allocation.BatchId); Assert.Equal(warehouse, allocation.WarehouseId);
        Assert.Equal(2m, allocation.Quantity); Assert.Equal(new DateTimeOffset(2027, 1, 12, 0, 40, 0, TimeSpan.Zero), allocation.EstimatedArrivalAt);
        // Eight days, sixteen hours and twenty minutes; allocation retains the unrounded decimal hours.
        Assert.InRange(allocation.RemainingShelfLifeHours, 208.333333333m, 208.333333334m); Assert.Equal("Allocated", Assert.Single(f.Store.Traces).Outcome);
        var price = Assert.Single(f.Store.Prices); Assert.Equal(version.Id, price.AllocationPlanVersionId); Assert.Equal(180m, price.Amount);
        Assert.Equal("Succeeded", f.Run.Status); Assert.Equal(5, f.Run.Version); Assert.Equal(1, f.Store.Saves); Assert.Equal(1, f.Store.Clears);
        Assert.All(eta.Store.Tokens, ct => Assert.Equal(f.Cancellation.Token, ct));
        Assert.All(transit.Store.Calls, call => Assert.Equal(f.Cancellation.Token, call.Token));
        Assert.Equal((At, f.Cancellation.Token), Assert.Single(f.Discounts.Reads));
    }
    [Fact, Trait("CaseId", "RUN-PLAN-08"), Trait("Classification", "B")]
    public async Task Empty_snapshot_persists_an_empty_proposal_and_completes_the_run()
    {
        using var f = new Fixture(); f.Store.View = f.Store.Tracked = new(f.Run, [], [], []);
        var result = await f.Plan(); Assert.Equal(At, result.PricedAt); Assert.Empty(result.Orders);
        var version = Assert.Single(f.Store.Versions); Assert.Equal(1, version.VersionNumber);
        Assert.Equal(0, version.FulfilledOrderCount); Assert.Equal(0, version.ShortOrderCount); Assert.Equal(0m, version.TotalFinalAmount);
        Assert.Equal("Succeeded", f.Run.Status); Assert.Equal(5, f.Run.Version); Assert.Equal(At, f.Run.CompletedAt);
        Assert.Empty(f.Store.Traces); Assert.Empty(f.Store.Allocations); Assert.Equal(1, f.Store.Saves); Assert.Equal(1, f.Store.Clears);
    }
    [Fact, Trait("CaseId", "RUN-PLAN-09"), Trait("Classification", "B")]
    public async Task Run_disappearing_between_read_and_transaction_does_not_publish_a_proposal()
    {
        using var f = new Fixture(); f.Store.Tracked = null;
        var error = await Assert.ThrowsAsync<AllocationRunOperationException>(() => f.Plan());
        Assert.Equal("not_found", error.Code); Assert.Equal("Allocation run disappeared while planning.", error.Message);
        Assert.Equal("FindViewForUpdateAsync", f.Store.Calls[^1]); f.Unchanged();
    }
    [Fact, Trait("CaseId", "RUN-PLAN-10"), Trait("Classification", "B")]
    public async Task First_proposal_starts_at_version_one_when_no_history_exists()
    {
        using var f = new Fixture(); await f.Plan(); f.ShortageSaved(1);
        Assert.Contains("MaxPlanVersionNumberAsync", f.Store.Calls); Assert.Null(f.Store.Live);
    }
}
