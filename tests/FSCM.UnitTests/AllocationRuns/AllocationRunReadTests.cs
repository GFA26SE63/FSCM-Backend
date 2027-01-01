using System.Text.Json;
using FSCM.Application.Features.AllocationRuns;
using FSCM.Domain.Entities;
using static FSCM.UnitTests.AllocationRuns.AllocationRunReadFixture;

namespace FSCM.UnitTests.AllocationRuns;

[Trait("ProductionMethod", "AllocationRunService.GetAsync(Guid runId, CancellationToken cancellationToken)")]
public sealed class AllocationRunReadTests
{
    private static async Task<AllocationRunResult> Read(AllocationRunReadFixture fixture)
    {
        using var cancellation = new CancellationTokenSource();
        try { return await fixture.Service.GetAsync(Id, cancellation.Token); }
        finally
        {
            var call = Assert.Single(fixture.Spy.Calls);
            Assert.Equal("FindViewAsync", call.Name); Assert.Equal(Id, call.Args[0]);
            Assert.Equal(cancellation.Token, call.Args[1]);
        }
    }

    [Fact, Trait("CaseId", "RUN-READ-01"), Trait("Classification", "N")]
    public async Task Order_and_line_snapshot_values_are_projected_without_repricing()
    {
        var f = new AllocationRunReadFixture(); var order = Order(1, "DH-01");
        var line = Line(order.Id, 1, "SKU-A");
        f.Spy.View = new(f.Spy.Run, [order], [line], []);
        var result = await Read(f); Header(result); Assert.Equal(0, result.OrderCount); Assert.Null(result.FailureReason);
        var actual = Assert.Single(result.Orders);
        Assert.Equal(order.Id, actual.Id); Assert.Equal(order.SalesOrderId, actual.SalesOrderId);
        Assert.Equal("DH-01", actual.OrderCode); Assert.Equal(Actor, actual.RetailerId);
        Assert.Equal(At.AddHours(-1), actual.AcceptedAt); Assert.Equal(new DateOnly(2027, 1, 12), actual.DeliveryDeadline);
        Assert.Equal(1, actual.PriorityRank); Assert.Equal("Fulfilled", actual.Status); Assert.Null(actual.ShortageReason);
        var detail = Assert.Single(actual.Lines);
        Assert.Equal(line.Id, detail.Id); Assert.Equal(line.SalesOrderLineId, detail.SalesOrderLineId);
        Assert.Equal(line.ProductId, detail.ProductId); Assert.Equal("SKU-A", detail.Sku);
        Assert.Equal(1, detail.LineNumber); Assert.Equal(5m, detail.OrderedQuantity);
        Assert.Equal(240, detail.TotalShelfLifeHours); Assert.Equal(.25m, detail.EffectiveMlorRatio);
        Assert.Equal("ProductDefault", detail.MlorSource); Assert.Equal(90m, detail.BaseNetUnitPrice);
        Assert.Equal(5m, detail.AllocatedQuantity); Assert.Empty(result.Pool);
    }

    [Fact, Trait("CaseId", "RUN-READ-02"), Trait("Classification", "N")]
    public async Task Orders_are_returned_by_priority_instead_of_store_enumeration_order()
    {
        var f = new AllocationRunReadFixture();
        f.Spy.View = new(f.Spy.Run, [Order(2, "DH-LATE"), Order(1, "DH-FIRST")], [], []);
        var result = await Read(f); Header(result);
        Assert.Equal(["DH-FIRST", "DH-LATE"], result.Orders.Select(x => x.OrderCode));
        Assert.Equal([1, 2], result.Orders.Select(x => x.PriorityRank));
    }

    [Fact, Trait("CaseId", "RUN-READ-03"), Trait("Classification", "N")]
    public async Task Lines_are_sorted_within_their_own_order_and_do_not_cross_order_boundaries()
    {
        var f = new AllocationRunReadFixture(); var first = Order(1, "DH-1"); var second = Order(2, "DH-2");
        f.Spy.View = new(f.Spy.Run, [first, second],
            [Line(first.Id, 2, "SKU-B"), Line(second.Id, 1, "SKU-C"), Line(first.Id, 1, "SKU-A")], []);
        var result = await Read(f);
        Assert.Equal(["SKU-A", "SKU-B"], result.Orders.First().Lines.Select(x => x.Sku));
        Assert.Equal("SKU-C", Assert.Single(result.Orders.Last().Lines).Sku);
    }

    [Fact, Trait("CaseId", "RUN-READ-04"), Trait("Classification", "N")]
    public async Task Pool_is_sorted_by_expiry_and_preserves_snapshot_remaining_and_inventory_version()
    {
        var f = new AllocationRunReadFixture(); var batch = Guid.NewGuid(); var warehouse = Guid.NewGuid(); var product = Guid.NewGuid();
        f.Spy.View = new(f.Spy.Run!, [], [],
        [new AllocationRunStock { Id = Guid.NewGuid(), AllocationRunId = Id, BatchId = Guid.NewGuid(), WarehouseId = warehouse, ProductId = product, ExpirationDate = new(2027, 2, 1), SnapshotQuantity = 3, RemainingQuantity = 3, InventoryVersion = 2, CreatedAt = At },
         new AllocationRunStock { Id = Guid.NewGuid(), AllocationRunId = Id, BatchId = batch, WarehouseId = warehouse, ProductId = product, ExpirationDate = new(2027, 1, 20), SnapshotQuantity = 10, RemainingQuantity = 4, InventoryVersion = 6, CreatedAt = At }]);
        var result = await Read(f); Assert.Equal(2, result.Pool.Count); var stock = result.Pool.First();
        Assert.Equal(batch, stock.BatchId); Assert.Equal(warehouse, stock.WarehouseId); Assert.Equal(product, stock.ProductId);
        Assert.Equal(new DateOnly(2027, 1, 20), stock.ExpirationDate); Assert.Equal(10m, stock.SnapshotQuantity);
        Assert.Equal(4m, stock.RemainingQuantity); Assert.Equal(6, stock.InventoryVersion);
        Assert.Equal(new DateOnly(2027, 2, 1), result.Pool.Last().ExpirationDate);
    }

    [Fact, Trait("CaseId", "RUN-READ-05"), Trait("Classification", "A")]
    public async Task Unknown_run_reports_not_found()
    {
        var f = new AllocationRunReadFixture(); f.Spy.View = null;
        var error = await Assert.ThrowsAsync<AllocationRunOperationException>(() => Read(f));
        Assert.Equal("not_found", error.Code); Assert.Equal("Allocation run was not found.", error.Message);
    }

    [Fact, Trait("CaseId", "RUN-READ-06"), Trait("Classification", "A")]
    public async Task Store_failure_is_propagated()
    {
        var f = new AllocationRunReadFixture(); f.Spy.FailOn = "FindViewAsync";
        Assert.Same(f.Spy.Failure, await Assert.ThrowsAsync<IOException>(() => Read(f)));
    }

    [Fact, Trait("CaseId", "RUN-READ-07"), Trait("Classification", "A")]
    public async Task Nonnumeric_weight_in_valid_JSON_is_not_silently_defaulted()
    {
        // AlgorithmSettings is jsonb: use valid JSON with an incompatible value, not invalid JSON text.
        var f = new AllocationRunReadFixture(); f.Spy.Run!.AlgorithmSettings = "{\"ShelfLifeWeight\":\"invalid\"}";
        await Assert.ThrowsAnyAsync<JsonException>(() => Read(f));
    }

    [Fact, Trait("CaseId", "RUN-READ-08"), Trait("Classification", "B")]
    public async Task Empty_snapshot_returns_empty_order_and_pool_collections()
    {
        var f = new AllocationRunReadFixture(); var result = await Read(f); Header(result);
        Assert.Equal(0, result.OrderCount); Assert.Empty(result.Orders); Assert.Empty(result.Pool);
    }

    [Fact, Trait("CaseId", "RUN-READ-09"), Trait("Classification", "B")]
    public async Task An_order_without_snapshot_lines_has_an_empty_line_collection()
    {
        var f = new AllocationRunReadFixture();
        var order = Order(1, "DH-EMPTY"); order.Status = "Short"; order.ShortageReason = "No stock";
        f.Spy.View = new(f.Spy.Run, [order], [], []); var result = await Read(f);
        var actual = Assert.Single(result.Orders); Assert.Empty(actual.Lines);
        Assert.Equal("Short", actual.Status); Assert.Equal("No stock", actual.ShortageReason);
    }

    [Fact, Trait("CaseId", "RUN-READ-10"), Trait("Classification", "B")]
    public async Task JSON_null_settings_report_a_conflict_instead_of_returning_a_null_policy()
    {
        var f = new AllocationRunReadFixture(); f.Spy.Run!.AlgorithmSettings = "null";
        var error = await Assert.ThrowsAsync<AllocationRunOperationException>(() => Read(f));
        Assert.Equal("conflict", error.Code);
        Assert.Equal("Run ALT-DH-0000000001-01 has unreadable algorithm settings.", error.Message);
    }
}
