using FSCM.Application.Features.AllocationRuns;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.AllocationRuns;

// One guard target per group. AllocationPolicyService is a replaceable collaborator;
// the stub overrides that collaborator only. No ETA/map/payment workflow is executed.
// Existing reservations are deliberately not counted as new free stock. Relational
// writes are forbidden by every unused IOrderStore member in the fixture.

[Trait("ProductionMethod", "AllocationDeliveryGuard.ValidateAsync(Guid orderId, CancellationToken ct)")]
public sealed class AllocationValidateTests
{
    [Fact, Trait("CaseId", "DELIVERY-GUARD-01"), Trait("Classification", "N")]
    public async Task An_already_reserved_allocation_is_checked_without_requiring_free_stock_again()
    {
        using var f = new DeliveryGuardFixture();
        await f.Validate(); f.ReadCandidates(); f.Unchanged();
        var position = Assert.Single(Assert.Single(f.Policy.CandidateCalls).Positions);
        Assert.Equal(0m, position.Balance.AvailableQuantity); Assert.Equal(5m, Assert.Single(f.Allocations).AllocatedQuantity);
    }

    [Fact, Trait("CaseId", "DELIVERY-GUARD-02"), Trait("Classification", "N")]
    public async Task An_unallocated_line_does_not_query_stock_or_routes()
    {
        using var f = new DeliveryGuardFixture();
        f.Allocations.Clear();
        await f.Validate(); f.ReadOrder(); f.Unchanged();
        Assert.Empty(f.Store.ProductReads); Assert.Empty(f.Store.PositionReads); Assert.Empty(f.Policy.CandidateCalls);
        Assert.Equal(f.Token, Assert.Single(f.Policy.WeightCalls));
    }

    [Fact, Trait("CaseId", "DELIVERY-GUARD-03"), Trait("Classification", "N")]
    public async Task Every_fragment_of_a_reserved_line_is_rechecked_by_its_batch_identity()
    {
        using var f = new DeliveryGuardFixture();
        var second = Guid.Parse("b5000000-0000-0000-0000-000000000002"); f.Line.OrderedQuantity = 10m;
        f.Allocations.Add(new() { Id = Guid.NewGuid(), SalesOrderLineId = DeliveryGuardFixture.LineId, BatchId = second,
            WarehouseId = DeliveryGuardFixture.WarehouseId, AllocatedQuantity = 5m });
        f.Store.Positions.Add(new(new Batch { Id = second, ProductId = DeliveryGuardFixture.ProductId, WarehouseId = DeliveryGuardFixture.WarehouseId, BatchCode = "B-002",
            Quantity = 5m, ProductionDate = new(2027, 1, 2), ExpirationDate = new(2027, 1, 11), ExpiryStatus = "Valid" },
            new InventoryBalance { BatchId = second, PhysicalQuantity = 5m, ReservedQuantity = 5m }, f.Warehouse, null, null));
        f.Policy.Pool.Add(f.Policy.Pool[0] with { BatchId = second, BatchCode = "B-002" });
        await f.Validate(); f.ReadStock(); f.Unchanged();
        Assert.Equal(new[] { DeliveryGuardFixture.BatchId, second }, Assert.Single(f.Policy.CandidateCalls).Positions.Select(p => p.Batch.Id));
        Assert.Equal(f.Token, Assert.Single(f.Policy.WeightCalls));
    }

    [Fact, Trait("CaseId", "DELIVERY-GUARD-04"), Trait("Classification", "A")]
    public async Task An_unknown_order_is_not_found_before_policy_or_stock_reads()
    {
        using var f = new DeliveryGuardFixture();
        f.Store.View = null;
        await f.OrderError("not_found", "Không tìm thấy đơn để kiểm tra điều kiện giao."); f.ReadOrder();
        Assert.Empty(f.Policy.WeightCalls); Assert.Empty(f.Policy.CandidateCalls); Assert.Empty(f.Store.ProductReads);
    }

    [Fact, Trait("CaseId", "DELIVERY-GUARD-05"), Trait("Classification", "A")]
    public async Task An_unpublished_product_cannot_keep_its_old_allocation()
    {
        using var f = new DeliveryGuardFixture();
        f.Store.Product = null;
        await f.OrderError("conflict", "Sản phẩm không còn được phép giao."); f.ReadOrder();
        Assert.Equal((DeliveryGuardFixture.ProductId, f.Token), Assert.Single(f.Store.ProductReads));
        Assert.Empty(f.Store.PositionReads); Assert.Empty(f.Policy.CandidateCalls);
    }

    [Fact, Trait("CaseId", "DELIVERY-GUARD-06"), Trait("Classification", "A")]
    public async Task A_reserved_batch_missing_from_route_candidates_blocks_fulfilment()
    {
        using var f = new DeliveryGuardFixture();
        f.Policy.Pool.Clear();
        await f.OrderError("conflict", "Batch của SKU-A không còn đạt ETA/MLOR; cần xử lý lại trước khi thanh toán hoặc xuất kho."); f.ReadCandidates();
    }

    [Fact, Trait("CaseId", "DELIVERY-GUARD-07"), Trait("Classification", "A")]
    public async Task A_production_recall_hold_blocks_the_reserved_batch()
    {
        using var f = new DeliveryGuardFixture();
        f.Store.Positions[0] = f.Store.Positions[0] with { ProductionRecallHeld = true };
        await f.OrderError("conflict", "Lô đã phân bổ của SKU-A đang bị giữ để thu hồi."); f.ReadCandidates();
    }

    [Fact, Trait("CaseId", "DELIVERY-GUARD-08"), Trait("Classification", "B")]
    public async Task Arrival_on_the_original_deadline_day_remains_eligible()
    {
        using var f = new DeliveryGuardFixture();
        f.Line.MlorMinimumLifeHours = null;
        f.Policy.Pool[0] = f.Policy.Pool[0] with { EstimatedArrivalAt = new(2027, 1, 10, 16, 59, 59, TimeSpan.Zero), EstimatedArrivalDate = new(2027, 1, 10) };
        await f.Validate(); f.ReadCandidates(); f.Unchanged();
        Assert.Equal(new DateOnly(2027, 1, 10), f.Order.RequestedDeliveryDate);
    }

    [Fact, Trait("CaseId", "DELIVERY-GUARD-09"), Trait("Classification", "B")]
    public async Task Arrival_at_the_next_Vietnam_day_is_after_the_original_deadline()
    {
        using var f = new DeliveryGuardFixture();
        f.Line.MlorMinimumLifeHours = null;
        f.Policy.Pool[0] = f.Policy.Pool[0] with { EstimatedArrivalAt = new(2027, 1, 10, 17, 0, 0, TimeSpan.Zero), EstimatedArrivalDate = new(2027, 1, 11) };
        await f.OrderError("conflict", "Batch của SKU-A không còn đạt ETA/MLOR; cần xử lý lại trước khi thanh toán hoặc xuất kho."); f.ReadCandidates();
    }

    [Fact, Trait("CaseId", "DELIVERY-GUARD-10"), Trait("Classification", "B")]
    public async Task One_tick_below_the_absolute_remaining_life_requirement_blocks_the_order()
    {
        using var f = new DeliveryGuardFixture();
        f.Policy.Pool[0] = f.Policy.Pool[0] with { EstimatedArrivalAt = new DateTimeOffset(2027, 1, 10, 11, 0, 0, TimeSpan.Zero).AddTicks(1) };
        await f.OrderError("conflict", "Batch của SKU-A không còn đạt ETA/MLOR; cần xử lý lại trước khi thanh toán hoặc xuất kho."); f.ReadCandidates();
    }

}

[Trait("ProductionMethod", "AllocationDeliveryGuard.ValidateDispatchAsync(ShipmentView shipment, DateTimeOffset departureAt, CancellationToken ct, bool useOriginalDeadline = true)")]
public sealed class AllocationValidateDispatchTests
{
    [Fact, Trait("CaseId", "DISPATCH-GUARD-01"), Trait("Classification", "N")]
    public async Task Dispatch_rechecks_the_exact_warehouse_batch_and_departure_instant()
    {
        using var f = new DeliveryGuardFixture();
        await f.Dispatch(); f.ReadDispatch(); f.Unchanged();
        Assert.Equal(DeliveryGuardFixture.WarehouseId, f.Shipment.WarehouseId);
        Assert.Equal(DeliveryGuardFixture.BatchId, Assert.Single(f.ShipmentView().Lines).BatchId);
    }

    [Fact, Trait("CaseId", "DISPATCH-GUARD-02"), Trait("Classification", "N")]
    public async Task Replacement_dispatch_uses_its_new_ETA_instead_of_the_original_deadline()
    {
        using var f = new DeliveryGuardFixture();
        f.Shipment.ReplacementCaseId = Guid.NewGuid(); f.Line.MlorMinimumLifeHours = null;
        f.Policy.Route = DeliveryGuardFixture.Route(new(2027, 1, 10, 17, 0, 0, TimeSpan.Zero));
        await f.Dispatch(); f.ReadDispatch(); f.Unchanged();
    }

    [Fact, Trait("CaseId", "DISPATCH-GUARD-03"), Trait("Classification", "N")]
    public async Task Retry_dispatch_uses_its_new_ETA_instead_of_the_original_deadline()
    {
        using var f = new DeliveryGuardFixture();
        f.Shipment.RetryOfShipmentId = Guid.NewGuid(); f.Line.MlorMinimumLifeHours = null;
        f.Policy.Route = DeliveryGuardFixture.Route(new(2027, 1, 10, 17, 0, 0, TimeSpan.Zero));
        await f.Dispatch(); f.ReadDispatch(); f.Unchanged();
    }

    [Fact, Trait("CaseId", "DISPATCH-GUARD-04"), Trait("Classification", "N")]
    public async Task Backorder_dispatch_uses_its_new_ETA_instead_of_the_original_deadline()
    {
        using var f = new DeliveryGuardFixture();
        f.Shipment.BackorderPart = 1; f.Line.MlorMinimumLifeHours = null;
        f.Policy.Route = DeliveryGuardFixture.Route(new(2027, 1, 10, 17, 0, 0, TimeSpan.Zero));
        await f.Dispatch(); f.ReadDispatch(); f.Unchanged();
    }

    [Fact, Trait("CaseId", "DISPATCH-GUARD-05"), Trait("Classification", "A")]
    public async Task A_missing_order_blocks_dispatch_before_route_lookup()
    {
        using var f = new DeliveryGuardFixture();
        f.Store.View = null;
        await f.DispatchError("Không tìm thấy đơn để kiểm tra điều kiện giao."); f.ReadOrder();
        Assert.Empty(f.Policy.DispatchCalls); Assert.Empty(f.Policy.WeightCalls); Assert.Empty(f.Store.ProductReads);
    }

    [Fact, Trait("CaseId", "DISPATCH-GUARD-06"), Trait("Classification", "A")]
    public async Task A_missing_route_blocks_dispatch_before_loading_products()
    {
        using var f = new DeliveryGuardFixture();
        f.Policy.Route = null;
        await f.DispatchError("Chuyến hàng không có tuyến giao hợp lệ để kiểm tra ETA/MLOR."); f.ReadOrder();
        Assert.Equal((DeliveryGuardFixture.WarehouseId, DeliveryGuardFixture.RetailerId, DeliveryGuardFixture.Now, f.Token), Assert.Single(f.Policy.DispatchCalls));
        Assert.Empty(f.Policy.WeightCalls); Assert.Empty(f.Store.ProductReads);
    }

    [Fact, Trait("CaseId", "DISPATCH-GUARD-07"), Trait("Classification", "A")]
    public async Task A_recalled_batch_cannot_leave_the_warehouse()
    {
        using var f = new DeliveryGuardFixture();
        f.Store.Positions[0] = f.Store.Positions[0] with { ProductionRecallHeld = true };
        await f.DispatchError("Lô B-001 đang bị giữ để thu hồi."); f.ReadDispatch();
    }

    [Fact, Trait("CaseId", "DISPATCH-GUARD-08"), Trait("Classification", "A")]
    public async Task Any_active_locked_quantity_blocks_outgoing_stock()
    {
        using var f = new DeliveryGuardFixture();
        f.Store.Positions[0] = f.Store.Positions[0] with { ActiveLockedQuantity = 1m };
        await f.DispatchError("Lô B-001 của SKU-A trên chuyến không còn đạt ETA/MLOR."); f.ReadDispatch();
    }

    [Fact, Trait("CaseId", "DISPATCH-GUARD-09"), Trait("Classification", "B")]
    public async Task Exactly_the_absolute_minimum_life_at_arrival_is_dispatchable()
    {
        using var f = new DeliveryGuardFixture();
        f.Policy.Route = DeliveryGuardFixture.Route(new(2027, 1, 10, 11, 0, 0, TimeSpan.Zero));
        await f.Dispatch(); f.ReadDispatch(); f.Unchanged(); Assert.Equal(30, f.Line.MlorMinimumLifeHours);
    }

    [Fact, Trait("CaseId", "DISPATCH-GUARD-10"), Trait("Classification", "B")]
    public async Task One_tick_below_the_absolute_minimum_life_is_not_dispatchable()
    {
        using var f = new DeliveryGuardFixture();
        f.Policy.Route = DeliveryGuardFixture.Route(new DateTimeOffset(2027, 1, 10, 11, 0, 0, TimeSpan.Zero).AddTicks(1));
        await f.DispatchError("Lô B-001 của SKU-A trên chuyến không còn đạt ETA/MLOR."); f.ReadDispatch();
    }

}
