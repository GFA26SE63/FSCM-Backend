using FSCM.Application.Features.Deliveries;
using FSCM.Domain.Authorization;
using static FSCM.UnitTests.Deliveries.DeliveryReadFixture;
using static FSCM.UnitTests.Deliveries.TransportFixture;
namespace FSCM.UnitTests.Deliveries;

// Partial: lookup, authorization and receipt projection provide seven independent cases.
[Trait("ProductionMethod", "DeliveryService.GetByOrderAsync(Guid orderId, Guid actorUserId, string actorRole, CancellationToken cancellationToken)")]
public sealed class DeliveryGetByOrderTests
{
    [Fact, Trait("CaseId", "DELIVERY-GET-01"), Trait("Classification", "N")]
    public async Task Delivered_order_maps_frozen_transport_and_receipt_evidence()
    {
        using var f = new DeliveryReadFixture(); f.Receipt(); f.ReceiptResult(await f.Read()); Assert.Equal(new[] { "FindByOrderAsync", "CanViewAsync" }, f.Store.Calls.Select(c => c.Method));
    }

    [Fact, Trait("CaseId", "DELIVERY-GET-02"), Trait("Classification", "A")]
    public async Task Unknown_delivery_is_not_found_before_authorization()
    {
        using var f = new DeliveryReadFixture(); f.Store.DeliveryView = null; await f.Error(() => f.Read(), "not_found", "Delivery was not found."); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "CanViewAsync");
    }

    [Fact, Trait("CaseId", "DELIVERY-GET-03"), Trait("Classification", "A")]
    public async Task Unlinked_retailer_cannot_view_the_delivery()
    {
        using var f = new DeliveryReadFixture(); f.Store.DeliveryView!.Retailer.UserAccountId = null; await f.Error(() => f.Read(), "forbidden", "You cannot view this delivery.");
    }

    [Fact, Trait("CaseId", "DELIVERY-GET-04"), Trait("Classification", "A")]
    public async Task Store_lookup_failure_is_propagated()
    {
        using var f = new DeliveryReadFixture(); var error = new IOException("delivery lookup unavailable"); f.Store.FailingMethod = "FindByOrderAsync"; f.Store.Failure = error; Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.Read())); Assert.Single(f.Store.Calls); f.NoWrites();
    }

    [Fact, Trait("CaseId", "DELIVERY-GET-05"), Trait("Classification", "A")]
    public async Task Authorization_lookup_failure_is_propagated()
    {
        using var f = new DeliveryReadFixture(); var error = new IOException("delivery permission unavailable"); f.Store.FailingMethod = "CanViewAsync"; f.Store.Failure = error; Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.Read())); Assert.Equal(2, f.Store.Calls.Count); f.NoWrites();
    }

    [Fact, Trait("CaseId", "DELIVERY-GET-06"), Trait("Classification", "B")]
    public async Task Delivery_without_receipt_preserves_the_optional_receipt()
    {
        using var f = new DeliveryReadFixture(); var result = await f.Read(); f.Header(result); Assert.Null(result.Receipt);
    }

    [Fact, Trait("CaseId", "DELIVERY-GET-07"), Trait("Classification", "B")]
    public async Task Receipt_without_items_is_projected_as_an_empty_collection()
    {
        using var f = new DeliveryReadFixture(); f.Receipt(); f.Store.DeliveryView = f.Store.DeliveryView! with { ReceiptItems = [] }; var result = await f.Read(); f.Header(result, true); var receipt = Assert.IsType<ReceiptConfirmationResult>(result.Receipt); Assert.Equal("Confirmed", receipt.Status); Assert.Empty(receipt.Items);
    }

}

[Trait("ProductionMethod", "DeliveryService.ListAsync(Guid actorUserId, string actorRole, string? status, CancellationToken cancellationToken)")]
public sealed class DeliveryListTests
{
    [Fact, Trait("CaseId", "DELIVERY-LIST-01"), Trait("Classification", "N")]
    public async Task Delivering_filter_maps_the_matching_delivery()
    {
        using var f = new DeliveryReadFixture(); var result = await f.List("Delivering"); f.Header(Assert.Single(result)); Assert.Contains(f.Store.Calls, c => c.Method == "ListAsync" && Equals(c.Argument, (Actor, SystemRoles.Operator, "Delivering")));
    }

    [Fact, Trait("CaseId", "DELIVERY-LIST-02"), Trait("Classification", "N")]
    public async Task Delivered_filter_includes_receipt_items()
    {
        using var f = new DeliveryReadFixture(); f.Receipt(); f.ReceiptResult(Assert.Single(await f.List("Delivered")));
    }

    [Fact, Trait("CaseId", "DELIVERY-LIST-03"), Trait("Classification", "N")]
    public async Task Provider_order_is_preserved_when_mapping_multiple_deliveries()
    {
        using var f = new DeliveryReadFixture(); var view = f.Store.DeliveryView!; var secondOrder = new FSCM.Domain.Entities.SalesOrder { Id = Guid.NewGuid(), OrderCode = "DH-0000000002", RetailerId = RetailerId }; var secondDelivery = new FSCM.Domain.Entities.Delivery { Id = Guid.NewGuid(), SalesOrderId = secondOrder.Id, AssignedAt = Now, Status = "Delivering" };
        f.Store.OtherDeliveries.Add(view with { Delivery = secondDelivery, Order = secondOrder }); var result = await f.List(); Assert.Equal(new[] { secondDelivery.Id, Id }, result.Select(r => r.Id)); Assert.Equal(new[] { "DH-0000000002", "DH-0000000001" }, result.Select(r => r.OrderCode)); f.NoWrites();
    }

    [Fact, Trait("CaseId", "DELIVERY-LIST-04"), Trait("Classification", "A")]
    public async Task Unsupported_status_is_rejected_before_store_access()
    {
        using var f = new DeliveryReadFixture(); await f.Error(() => f.List("Ready"), "validation_error", "Delivery status filter is invalid."); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "DELIVERY-LIST-05"), Trait("Classification", "A")]
    public async Task Status_filter_requires_exact_case()
    {
        using var f = new DeliveryReadFixture(); await f.Error(() => f.List("delivering"), "validation_error", "Delivery status filter is invalid."); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "DELIVERY-LIST-06"), Trait("Classification", "A")]
    public async Task Status_filter_is_not_trimmed()
    {
        using var f = new DeliveryReadFixture(); await f.Error(() => f.List(" Delivered "), "validation_error", "Delivery status filter is invalid."); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "DELIVERY-LIST-07"), Trait("Classification", "A")]
    public async Task Provider_failure_is_propagated()
    {
        using var f = new DeliveryReadFixture(); var error = new IOException("delivery list unavailable"); f.Store.FailingMethod = "ListAsync"; f.Store.Failure = error; Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.List())); f.NoWrites();
    }

    [Fact, Trait("CaseId", "DELIVERY-LIST-08"), Trait("Classification", "B")]
    public async Task No_deliveries_returns_an_empty_collection()
    {
        using var f = new DeliveryReadFixture(); f.Store.DeliveryView = null; Assert.Empty(await f.List()); f.NoWrites();
    }

    [Fact, Trait("CaseId", "DELIVERY-LIST-09"), Trait("Classification", "B")]
    public async Task Whitespace_status_is_forwarded_as_an_unfiltered_query()
    {
        using var f = new DeliveryReadFixture(); f.Header(Assert.Single(await f.List(" "))); Assert.Contains(f.Store.Calls, c => c.Method == "ListAsync" && Equals(c.Argument, (Actor, SystemRoles.Operator, " ")));
    }

    [Fact, Trait("CaseId", "DELIVERY-LIST-10"), Trait("Classification", "A")]
    public async Task Cancelled_read_is_forwarded_to_the_store_and_not_replaced_by_an_empty_list()
    {
        using var f = new DeliveryReadFixture();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            f.Service.ListAsync(Actor, SystemRoles.Operator, null, cancellation.Token));
        Assert.Equal(cancellation.Token, error.CancellationToken);
        var call = Assert.Single(f.Store.Calls);
        Assert.Equal("ListAsync", call.Method);
        Assert.Equal(cancellation.Token, call.Token);
        f.NoWrites(cancellation.Token);
    }

}
