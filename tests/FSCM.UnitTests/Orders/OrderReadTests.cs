using FSCM.Application.Features.Orders;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;
using static FSCM.UnitTests.Orders.OrderCaptureFixture;

namespace FSCM.UnitTests.Orders;

[Trait("ProductionMethod", "OrderService.GetAsync(Guid orderId, Guid actorUserId, string actorRole, CancellationToken cancellationToken)")]
public sealed class OrderGetTests
{
    [Fact, Trait("CaseId", "ORDER-GET-01"), Trait("Classification", "N")]
    public async Task Sales_detail_projects_the_captured_order_and_line_snapshots()
    {
        using var f = new OrderReadFixture(); f.Detail(await f.Read()); Assert.Equal((OrderId, false), f.Store.Calls[0].Argument);
    }

    [Fact, Trait("CaseId", "ORDER-GET-02"), Trait("Classification", "N")]
    public async Task Retailer_detail_masks_legacy_ranking_metrics_but_keeps_current_fragment_fields()
    {
        using var f = new OrderReadFixture(); f.WithAllocationContext(); var result = await f.Read(SystemRoles.Retailer); f.Detail(result, SystemRoles.Retailer, true); Assert.Null(result.AllocationRunId); Assert.Null(result.AllocationAudit);
        var fragment = Assert.Single(Assert.Single(result.Lines).AllocationFragments); Assert.Equal(.75m, fragment.WeightedScore); Assert.Equal(1200m, fragment.DistanceMeters); Assert.Equal(90m, fragment.FinalUnitPrice);
    }

    [Fact, Trait("CaseId", "ORDER-GET-03"), Trait("Classification", "N")]
    public async Task Staff_detail_returns_locked_allocation_price_breakdown_and_warehouse_progress()
    {
        using var f = new OrderReadFixture(); f.WithAllocationContext(); var result = await f.Read(SystemRoles.Operator); f.Detail(result, SystemRoles.Operator, true);
        Assert.Equal(Responsible, result.AllocationRunId); Assert.Equal("RUN01", result.AllocationRunCode); Assert.Equal(Now, result.OfficialPricedAt); Assert.Equal("Allocated", result.AllocationResult);
        var warehouse = Assert.Single(result.WarehouseProgress); Assert.Equal(GroupId, warehouse.WarehouseId); Assert.Equal("WH01", warehouse.WarehouseCode); Assert.Equal(2m, warehouse.PlannedQuantity); Assert.Equal(0m, warehouse.PickedQuantity); Assert.Equal(0m, warehouse.ReceivedQuantity);
        var fragment = Assert.Single(Assert.Single(result.Lines).AllocationFragments); Assert.Equal(100m, fragment.ListUnitPrice); Assert.Equal(10m, fragment.ShelfLifeDiscountPerUnit); Assert.Equal(180m, fragment.NetAmount);
    }

    [Fact, Trait("CaseId", "ORDER-GET-04"), Trait("Classification", "A")]
    public async Task Unknown_order_is_rejected_before_authorization()
    {
        using var f = new OrderReadFixture(); f.Store.Orders.Clear(); f.Store.ReadView = null; await f.Error(() => f.Read(), "not_found", "Order was not found."); Assert.Single(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "ORDER-GET-05"), Trait("Classification", "A")]
    public async Task Sales_cannot_read_an_order_created_by_another_salesperson()
    {
        using var f = new OrderReadFixture(); f.Order.CreatedByUserId = Responsible; await f.Error(() => f.Read(), "forbidden", "User cannot access this order.");
    }

    [Fact, Trait("CaseId", "ORDER-GET-06"), Trait("Classification", "A")]
    public async Task Warehouse_keeper_without_a_related_warehouse_order_is_denied()
    {
        using var f = new OrderReadFixture(); await f.Error(() => f.Read(SystemRoles.WarehouseKeeper), "forbidden", "User cannot access this order."); Assert.Empty(f.Store.WarehouseOrderIds);
    }

    [Fact, Trait("CaseId", "ORDER-GET-07"), Trait("Classification", "A")]
    public async Task Order_lookup_failure_is_preserved()
    {
        using var f = new OrderReadFixture(); var failure = new IOException("order read failed"); f.Store.FailingMethod = "FindAsync"; f.Store.Failure = failure; Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => f.Read())); f.NoWrites();
    }

    [Fact, Trait("CaseId", "ORDER-GET-08"), Trait("Classification", "A")]
    public async Task Retailer_authorization_query_failure_is_preserved()
    {
        using var f = new OrderReadFixture(); var failure = new IOException("order read failed"); f.Store.FailingMethod = "CanViewAsync"; f.Store.Failure = failure; Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => f.Read(SystemRoles.Retailer))); f.NoWrites();
    }

    [Fact, Trait("CaseId", "ORDER-GET-09"), Trait("Classification", "B")]
    public async Task Confirmed_amount_equal_to_adjusted_amount_has_zero_outstanding()
    {
        using var f = new OrderReadFixture(); f.WithPayment(confirmed: 150); f.PaymentChecked(await f.Read(), 0, 150);
    }

    [Fact, Trait("CaseId", "ORDER-GET-10"), Trait("Classification", "B")]
    public async Task Confirmed_amount_one_cent_above_adjusted_amount_is_clamped_to_zero()
    {
        using var f = new OrderReadFixture(); f.WithPayment(confirmed: 150.01m); f.PaymentChecked(await f.Read(), 0, 150.01m);
    }

}

[Trait("ProductionMethod", "OrderService.GetByCodeAsync(string orderCode, Guid actorUserId, string actorRole, CancellationToken cancellationToken)")]
public sealed class OrderGetByCodeTests
{
    [Fact, Trait("CaseId", "ORDER-GETBYCODE-01"), Trait("Classification", "N")]
    public async Task Code_lookup_trims_and_uppercases_before_querying_the_provider()
    {
        using var f = new OrderReadFixture(); f.Detail(await f.Code()); Assert.Equal(("DH-0000000002", false), f.Store.Calls[0].Argument);
    }

    [Fact, Trait("CaseId", "ORDER-GETBYCODE-02"), Trait("Classification", "N")]
    public async Task Purchase_order_alias_returns_the_original_sales_order_identity()
    {
        using var f = new OrderReadFixture(); f.Store.PurchaseOrderAliases["PO-0000000002"] = OrderId; var result = await f.Code(" po-0000000002 "); f.Detail(result); Assert.Equal("DH-0000000002", result.OrderCode); Assert.Equal(("PO-0000000002", false), f.Store.Calls[0].Argument);
    }

    [Fact, Trait("CaseId", "ORDER-GETBYCODE-03"), Trait("Classification", "N")]
    public async Task Retailer_code_lookup_masks_the_MLOR_configuration()
    {
        using var f = new OrderReadFixture(); f.Detail(await f.Code(role: SystemRoles.Retailer), SystemRoles.Retailer);
    }

    [Fact, Trait("CaseId", "ORDER-GETBYCODE-04"), Trait("Classification", "A")]
    public async Task Unknown_code_is_reported_before_authorization()
    {
        using var f = new OrderReadFixture(); await f.Error(() => f.Code("DH-9999999999"), "not_found", "Order was not found."); Assert.Single(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "ORDER-GETBYCODE-05"), Trait("Classification", "A")]
    public async Task Sales_ownership_is_checked_after_code_resolution()
    {
        using var f = new OrderReadFixture(); f.Order.CreatedByUserId = Responsible; await f.Error(() => f.Code(), "forbidden", "User cannot access this order.");
    }

    [Fact, Trait("CaseId", "ORDER-GETBYCODE-06"), Trait("Classification", "A")]
    public async Task Code_lookup_failure_is_preserved()
    {
        using var f = new OrderReadFixture(); var failure = new IOException("order read failed"); f.Store.FailingMethod = "FindByCodeAsync"; f.Store.Failure = failure; Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => f.Code())); f.NoWrites();
    }

    [Fact, Trait("CaseId", "ORDER-GETBYCODE-07"), Trait("Classification", "B")]
    public async Task Two_character_code_is_rejected_before_provider_access()
    {
        using var f = new OrderReadFixture(); await f.Error(() => f.Code("AB"), "validation_error", "Order code is invalid."); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "ORDER-GETBYCODE-08"), Trait("Classification", "B")]
    public async Task Three_character_execution_document_code_is_accepted()
    {
        using var f = new OrderReadFixture(); f.Order.OrderCode = "ABC"; f.Detail(await f.Code(" abc ")); Assert.Equal(("ABC", false), f.Store.Calls[0].Argument);
    }

    [Fact, Trait("CaseId", "ORDER-GETBYCODE-09"), Trait("Classification", "B")]
    public async Task Code_at_50_characters_is_accepted()
    {
        using var f = new OrderReadFixture(); f.Order.OrderCode = new string('A', 50); f.Detail(await f.Code(new string('a', 50))); Assert.Equal((new string('A', 50), false), f.Store.Calls[0].Argument);
    }

    [Fact, Trait("CaseId", "ORDER-GETBYCODE-10"), Trait("Classification", "B")]
    public async Task Code_at_51_characters_is_rejected_before_provider_access()
    {
        using var f = new OrderReadFixture(); await f.Error(() => f.Code(new string('a', 51)), "validation_error", "Order code is invalid."); Assert.Empty(f.Store.Calls);
    }

}

[Trait("ProductionMethod", "OrderService.GetTimelineAsync(Guid orderId, Guid actorUserId, string actorRole, CancellationToken cancellationToken)")]
public sealed class OrderGetTimelineTests
{
    [Fact, Trait("CaseId", "ORDER-GETTIMELINE-01"), Trait("Classification", "N")]
    public async Task History_is_sorted_by_change_time_instead_of_provider_order()
    {
        using var f = new OrderReadFixture(); var late = new OrderStatusHistory { Id = Guid.NewGuid(), SalesOrderId = OrderId, FromStatus = OrderStatuses.Allocating, ToStatus = OrderStatuses.Quoted, ChangedAt = Now, ChangedByUserId = Responsible, Reason = "quoted" };
        f.View = f.View with { History = [late, f.Store.ExistingHistory[0]] }; var result = await f.Timeline(); Assert.Equal(OrderId, result.OrderId); Assert.Equal("DH-0000000002", result.OrderCode);
        Assert.Equal(new[] { OrderStatuses.Allocating, OrderStatuses.Quoted }, result.Events.Select(e => e.ToStatus)); Assert.Equal(new[] { Now.AddMinutes(-5), Now }, result.Events.Select(e => e.ChangedAt)); Assert.Equal(Responsible, result.Events.Last().ChangedByUserId); Assert.Equal("quoted", result.Events.Last().Reason); f.NoWrites();
    }

    [Fact, Trait("CaseId", "ORDER-GETTIMELINE-02"), Trait("Classification", "N")]
    public async Task Shipment_links_are_sorted_by_identity_and_keep_receipt_times()
    {
        using var f = new OrderReadFixture(); var low = Guid.Parse("af000000-0000-0000-0000-000000000011"); var high = Guid.Parse("af000000-0000-0000-0000-000000000012");
        f.View = f.View with { Shipments = [new(high, "Delivering", Now, null), new(low, "Delivered", Now.AddHours(-2), Now.AddHours(-1))] };
        var result = await f.Timeline(); Assert.Equal(new[] { low, high }, result.Shipments.Select(s => s.Id)); Assert.Equal(Now.AddHours(-1), result.Shipments.First().DeliveredAt); Assert.Null(result.Shipments.Last().DeliveredAt); Assert.Equal(Now, result.Shipments.Last().DispatchedAt); f.NoWrites();
    }

    [Fact, Trait("CaseId", "ORDER-GETTIMELINE-03"), Trait("Classification", "N")]
    public async Task Allocated_timeline_projects_the_run_identity_and_result()
    {
        using var f = new OrderReadFixture(); f.WithAllocationContext(); var result = await f.Timeline(); Assert.Equal(OrderStatuses.Quoted, result.CurrentStatus); Assert.Equal("Allocated", result.AllocationState); Assert.Equal(Responsible, result.AllocationRunId); Assert.Equal("Allocated", result.AllocationResult); f.NoWrites();
    }

    [Fact, Trait("CaseId", "ORDER-GETTIMELINE-04"), Trait("Classification", "N")]
    public async Task Retailer_timeline_of_an_unreviewed_execution_is_not_subject_to_detail_masking()
    {
        using var f = new OrderReadFixture(); f.WithAllocationContext(); f.Order.ReviewedAt = null; var result = await f.Timeline(SystemRoles.Retailer);
        Assert.Equal(OrderId, result.OrderId); Assert.Equal(OrderStatuses.Quoted, result.CurrentStatus); Assert.Equal(Responsible, result.AllocationRunId); Assert.Equal("Allocated", result.AllocationResult); Assert.Single(result.Events); f.NoWrites();
    }

    [Fact, Trait("CaseId", "ORDER-GETTIMELINE-05"), Trait("Classification", "A")]
    public async Task Unknown_order_is_rejected_before_timeline_projection()
    {
        using var f = new OrderReadFixture(); f.Store.Orders.Clear(); f.Store.ReadView = null; await f.Error(() => f.Timeline(), "not_found", "Order was not found."); Assert.Single(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "ORDER-GETTIMELINE-06"), Trait("Classification", "A")]
    public async Task Sales_cannot_read_another_creators_timeline()
    {
        using var f = new OrderReadFixture(); f.Order.CreatedByUserId = Responsible; await f.Error(() => f.Timeline(), "forbidden", "User cannot access this order.");
    }

    [Fact, Trait("CaseId", "ORDER-GETTIMELINE-07"), Trait("Classification", "A")]
    public async Task Timeline_order_lookup_failure_is_preserved()
    {
        using var f = new OrderReadFixture(); var failure = new IOException("order read failed"); f.Store.FailingMethod = "FindAsync"; f.Store.Failure = failure; Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => f.Timeline())); f.NoWrites();
    }

    [Fact, Trait("CaseId", "ORDER-GETTIMELINE-08"), Trait("Classification", "A")]
    public async Task Retailer_timeline_authorization_failure_is_preserved()
    {
        using var f = new OrderReadFixture(); var failure = new IOException("order read failed"); f.Store.FailingMethod = "CanViewAsync"; f.Store.Failure = failure; Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => f.Timeline(SystemRoles.Retailer))); f.NoWrites();
    }

    [Fact, Trait("CaseId", "ORDER-GETTIMELINE-09"), Trait("Classification", "B")]
    public async Task Preallocation_timeline_has_zero_shipments_and_no_run()
    {
        using var f = new OrderReadFixture(); var result = await f.Timeline(); Assert.Equal("Allocating", result.AllocationState); Assert.Equal(OrderStatuses.Allocating, result.CurrentStatus); Assert.Null(result.AllocationRunId); Assert.Null(result.AllocationResult); Assert.Empty(result.Shipments); Assert.Single(result.Events); f.NoWrites();
    }

    [Fact, Trait("CaseId", "ORDER-GETTIMELINE-10"), Trait("Classification", "B")]
    public async Task History_events_at_the_same_instant_are_tied_by_identity()
    {
        using var f = new OrderReadFixture(); var low = Guid.Parse("af000000-0000-0000-0000-000000000021"); var high = Guid.Parse("af000000-0000-0000-0000-000000000022");
        f.View = f.View with { History = [new() { Id = high, SalesOrderId = OrderId, ChangedAt = Now, ToStatus = OrderStatuses.Quoted, Reason = "second" }, new() { Id = low, SalesOrderId = OrderId, ChangedAt = Now, ToStatus = OrderStatuses.Allocating, Reason = "first" }] };
        var result = await f.Timeline(); Assert.Equal(new[] { "first", "second" }, result.Events.Select(e => e.Reason)); Assert.All(result.Events, e => Assert.Equal(Now, e.ChangedAt)); f.NoWrites();
    }

}

[Trait("ProductionMethod", "OrderService.ListAsync(Guid actorUserId, string actorRole, OrderListQuery query, CancellationToken cancellationToken)")]
public sealed class OrderListTests
{
    [Fact, Trait("CaseId", "ORDER-LIST-01"), Trait("Classification", "N")]
    public async Task List_projects_the_scoped_provider_page_and_its_total_count()
    {
        using var f = new OrderReadFixture(); f.Page(); f.Store.PageTotal = 7; f.Listed(await f.List(), total: 7); Assert.Equal(1, f.Store.PageRows.Count); Assert.Single(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "ORDER-LIST-02"), Trait("Classification", "N")]
    public async Task Retailer_search_and_sort_filters_are_forwarded_without_client_side_reinterpretation()
    {
        using var f = new OrderReadFixture(); f.Page(); var query = new OrderListQuery(null, RetailerId, true, " Corner ", 1, 20, "asc"); f.Listed(await f.List(query));
        var call = Assert.Single(f.Store.Calls); Assert.Equal("ListAsync", call.Method); var input = Assert.IsType<(Guid, string, OrderListQuery)>(call.Argument); Assert.Equal(Actor, input.Item1); Assert.Equal(SystemRoles.Sales, input.Item2); Assert.Same(query, input.Item3);
    }

    [Fact, Trait("CaseId", "ORDER-LIST-03"), Trait("Classification", "N")]
    public async Task History_group_filter_is_accepted_for_a_withdrawn_provider_result()
    {
        using var f = new OrderReadFixture(); f.Order.Status = OrderStatuses.Withdrawn; f.Page(); var result = await f.List(new(OrderListGroups.History, null, false, null, 1, 20)); f.Listed(result); Assert.Equal("NotApplicable", Assert.Single(result.Items).AllocationState);
    }

    [Fact, Trait("CaseId", "ORDER-LIST-04"), Trait("Classification", "A")]
    public async Task Unknown_status_is_rejected_before_store_access()
    {
        using var f = new OrderReadFixture(); await f.Error(() => f.List(new("Invented", null, false, null, 1, 20)), "validation_error", "Order status filter is invalid."); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "ORDER-LIST-05"), Trait("Classification", "A")]
    public async Task Uppercase_sort_direction_is_rejected()
    {
        using var f = new OrderReadFixture(); await f.Error(() => f.List(new(null, null, false, null, 1, 20, "ASC")), "validation_error", "Order sort must be asc or desc."); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "ORDER-LIST-06"), Trait("Classification", "B")]
    public async Task Page_zero_is_rejected_before_provider_access()
    {
        using var f = new OrderReadFixture(); await f.Error(() => f.List(new(null, null, false, null, 0, 20)), "validation_error", "Page must be at least 1 and pageSize must be between 1 and 100."); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "ORDER-LIST-07"), Trait("Classification", "B")]
    public async Task Page_size_zero_is_rejected_before_provider_access()
    {
        using var f = new OrderReadFixture(); await f.Error(() => f.List(new(null, null, false, null, 1, 0)), "validation_error", "Page must be at least 1 and pageSize must be between 1 and 100."); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "ORDER-LIST-08"), Trait("Classification", "B")]
    public async Task Maximum_page_size_100_is_forwarded_and_returns_the_actual_available_rows()
    {
        using var f = new OrderReadFixture(); f.Page(); f.Listed(await f.List(new(null, null, false, null, 1, 100)), size: 100);
    }

    [Fact, Trait("CaseId", "ORDER-LIST-09"), Trait("Classification", "B")]
    public async Task Page_size_101_is_rejected_before_provider_access()
    {
        using var f = new OrderReadFixture(); await f.Error(() => f.List(new(null, null, false, null, 1, 101)), "validation_error", "Page must be at least 1 and pageSize must be between 1 and 100."); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "ORDER-LIST-10"), Trait("Classification", "B")]
    public async Task Search_at_201_characters_is_rejected_before_provider_access()
    {
        using var f = new OrderReadFixture(); await f.Error(() => f.List(new(null, null, false, new string('x', 201), 1, 20)), "validation_error", "Search cannot exceed 200 characters."); Assert.Empty(f.Store.Calls);
    }

}

[Trait("ProductionMethod", "OrderService.EnsurePricingScopeAsync(Guid? retailerId, Guid actorUserId, string actorRole, CancellationToken cancellationToken)")]
public sealed class OrderEnsurePricingScopeTests
{
    [Fact, Trait("CaseId", "ORDER-ENSUREPRICINGSCOPE-01"), Trait("Classification", "N")]
    public async Task Admin_bypasses_retailer_scope_lookup_even_for_an_unrelated_store()
    {
        using var f = new OrderReadFixture(); await f.Scope(Guid.NewGuid(), SystemRoles.Admin); f.NoWrites(); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "ORDER-ENSUREPRICINGSCOPE-02"), Trait("Classification", "N")]
    public async Task Operator_can_request_unscoped_pricing_without_a_store_lookup()
    {
        using var f = new OrderReadFixture(); await f.Scope(role: SystemRoles.Operator); f.NoWrites(); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "ORDER-ENSUREPRICINGSCOPE-03"), Trait("Classification", "N")]
    public async Task Sales_pricing_requires_its_active_territory_context()
    {
        using var f = new OrderReadFixture(); await f.Scope(RetailerId); f.ScopeChecked("FindRetailerContextAsync", (Actor, RetailerId));
    }

    [Fact, Trait("CaseId", "ORDER-ENSUREPRICINGSCOPE-04"), Trait("Classification", "N")]
    public async Task Retailer_pricing_uses_the_linked_profile_context()
    {
        using var f = new OrderReadFixture(); await f.Scope(RetailerId, SystemRoles.Retailer); f.ScopeChecked("FindLinkedRetailerContextAsync", (Actor, RetailerId));
    }

    [Fact, Trait("CaseId", "ORDER-ENSUREPRICINGSCOPE-05"), Trait("Classification", "A")]
    public async Task Retailer_cannot_request_pricing_without_its_store_identity()
    {
        using var f = new OrderReadFixture(); await f.Error(() => f.Scope(role: SystemRoles.Retailer), "forbidden", "Retailer pricing requires the linked store."); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "ORDER-ENSUREPRICINGSCOPE-06"), Trait("Classification", "A")]
    public async Task Sales_outside_the_assigned_territory_is_denied()
    {
        using var f = new OrderReadFixture(); f.Store.TerritoryAllowed = false; await f.Error(() => f.Scope(RetailerId), "forbidden", "Sales can only request retailer pricing inside the assigned territory."); f.ScopeChecked("FindRetailerContextAsync", (Actor, RetailerId));
    }

    [Fact, Trait("CaseId", "ORDER-ENSUREPRICINGSCOPE-07"), Trait("Classification", "A")]
    public async Task Retailer_cannot_use_another_users_profile()
    {
        using var f = new OrderReadFixture(); f.Store.Retailer.UserAccountId = Responsible; await f.Error(() => f.Scope(RetailerId, SystemRoles.Retailer), "forbidden", "Sales can only request retailer pricing inside the assigned territory."); f.ScopeChecked("FindLinkedRetailerContextAsync", (Actor, RetailerId));
    }

    [Fact, Trait("CaseId", "ORDER-ENSUREPRICINGSCOPE-08"), Trait("Classification", "A")]
    public async Task Territory_lookup_failure_is_preserved()
    {
        using var f = new OrderReadFixture(); var failure = new IOException("order read failed"); f.Store.FailingMethod = "FindRetailerContextAsync"; f.Store.Failure = failure; Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => f.Scope(RetailerId))); f.NoWrites();
    }

    [Fact, Trait("CaseId", "ORDER-ENSUREPRICINGSCOPE-09"), Trait("Classification", "A")]
    public async Task Linked_profile_lookup_failure_is_preserved()
    {
        using var f = new OrderReadFixture(); var failure = new IOException("order read failed"); f.Store.FailingMethod = "FindLinkedRetailerContextAsync"; f.Store.Failure = failure; Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => f.Scope(RetailerId, SystemRoles.Retailer))); f.NoWrites();
    }

    [Fact, Trait("CaseId", "ORDER-ENSUREPRICINGSCOPE-10"), Trait("Classification", "B")]
    public async Task Null_optional_store_allows_sales_pricing_without_any_context_lookup()
    {
        using var f = new OrderReadFixture(); await f.Scope(); f.NoWrites(); Assert.Empty(f.Store.Calls);
    }

}
