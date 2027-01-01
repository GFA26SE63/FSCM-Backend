using FSCM.Application.Features.Shipments;
using FSCM.Domain.Entities;
namespace FSCM.UnitTests.Shipments;

[Trait("ProductionMethod", "ShipmentDispatchReadService.ReadAsync(Guid[] orderIds, Guid actor, string role, CancellationToken ct)")]
public sealed class DispatchReadinessBatchTests
{
    private static readonly Guid Id = Guid.Parse("cf100000-0000-0000-0000-000000000001");
    private static readonly Guid Actor = Guid.Parse("cf100000-0000-0000-0000-000000000002");
    private static readonly Guid Warehouse = Guid.Parse("cf100000-0000-0000-0000-000000000003");
    private static readonly Guid Shipment = Guid.Parse("cf100000-0000-0000-0000-000000000004");
    private static ShipmentReadinessSnapshot Snapshot(Guid? id = null, string code = "DH-0000000001", string method = "Credit", string? payment = null, bool part = true)
        => new(new SalesOrder { Id = id ?? Id, OrderCode = code, PaymentMethod = method, Status = part ? "Picking" : method == "Prepaid" ? "PaymentPending" : "OutOfStock", Version = 3 }, part ? [new ShipmentReadinessPartResult(Shipment, "SHIP-000001", Warehouse, "WH-01", "Ready", null)] : [], [], payment);
    private static Task<IReadOnlyCollection<OrderShipmentReadinessResult>> Read(DispatchReadStoreSpy store, Guid[] ids, CancellationToken ct)
        => new ShipmentDispatchReadService(store).ReadAsync(ids, Actor, "Operator", ct);
    private static void Call(DispatchReadStoreSpy store, CancellationToken ct, params Guid[] expected)
    { var call = Assert.Single(store.Calls); Assert.Equal("Readiness", call.Method); Assert.Equal(expected, Assert.IsType<Guid[]>(call.Input)); Assert.Equal(Actor, call.Actor); Assert.Equal("Operator", call.Role); Assert.Equal(ct, call.Token); Assert.Null(call.Query); }
    private static void Ready(OrderShipmentReadinessResult row, bool parts = true)
    {
        Assert.True(row.IsReady); Assert.True(row.PaymentSettled); Assert.False(row.HasException); Assert.Empty(row.BlockingReasons);
        if (parts) Assert.Equal(new ShipmentReadinessPartResult(Shipment, "SHIP-000001", Warehouse, "WH-01", "Ready", null), Assert.Single(row.Parts)); else Assert.Empty(row.Parts);
    }
    [Fact, Trait("CaseId", "DISPATCH-READINESS-01"), Trait("Classification", "N")]
    public async Task Ready_credit_order_maps_exact_identity_parts_and_payment_gate()
    {
        using var token = new CancellationTokenSource(); var store = new DispatchReadStoreSpy(); var snapshot = Snapshot(); store.ReadSnapshots.Add(snapshot); var row = Assert.Single(await Read(store, [Id], token.Token));
        Assert.Equal(Id, row.SalesOrderId); Assert.Equal("DH-0000000001", row.OrderCode); Ready(row); Call(store, token.Token, Id); Assert.Equal("Picking", snapshot.Order.Status); Assert.Equal(3, snapshot.Order.Version);
    }
    [Fact, Trait("CaseId", "DISPATCH-READINESS-02"), Trait("Classification", "N")]
    public async Task Unpaid_prepaid_order_is_blocked_even_without_picking_parts()
    {
        using var token = new CancellationTokenSource(); var store = new DispatchReadStoreSpy(); store.ReadSnapshots.Add(Snapshot(method: "Prepaid", payment: "Unpaid", part: false)); var row = Assert.Single(await Read(store, [Id], token.Token));
        Assert.Equal(Id, row.SalesOrderId); Assert.Equal("DH-0000000001", row.OrderCode); Assert.False(row.IsReady); Assert.False(row.PaymentSettled); Assert.False(row.HasException); Assert.Empty(row.Parts); Assert.Equal("Don tra truoc chua thanh toan du, chua du dieu kien xuat kho.", Assert.Single(row.BlockingReasons)); Call(store, token.Token, Id);
    }
    [Fact, Trait("CaseId", "DISPATCH-READINESS-03"), Trait("Classification", "N")]
    public async Task Warehouse_exception_is_preserved_in_the_batch_decision()
    {
        using var token = new CancellationTokenSource(); var store = new DispatchReadStoreSpy(); var part = new ShipmentReadinessPartResult(Shipment, "SHIP-000001", Warehouse, "WH-01", "Exception", "damaged cartons"); store.ReadSnapshots.Add(Snapshot() with { Parts = [part] });
        var row = Assert.Single(await Read(store, [Id], token.Token)); Assert.Equal(Id, row.SalesOrderId); Assert.Equal("DH-0000000001", row.OrderCode); Assert.False(row.IsReady); Assert.True(row.PaymentSettled); Assert.True(row.HasException); Assert.Equal(part, Assert.Single(row.Parts)); Assert.Equal("Kho WH-01 dang co ngoai le: damaged cartons.", Assert.Single(row.BlockingReasons)); Call(store, token.Token, Id);
    }
    [Fact, Trait("CaseId", "DISPATCH-READINESS-04"), Trait("Classification", "N")]
    public async Task Duplicate_requested_ids_are_deduplicated_before_the_scope_read()
    {
        using var token = new CancellationTokenSource(); var store = new DispatchReadStoreSpy(); store.ReadSnapshots.Add(Snapshot()); Guid[] input = [Id, Id]; var row = Assert.Single(await Read(store, input, token.Token)); Ready(row); Assert.Equal(Id, row.SalesOrderId); Assert.Equal(new[] { Id, Id }, input); Call(store, token.Token, Id);
    }
    [Fact, Trait("CaseId", "DISPATCH-READINESS-05"), Trait("Classification", "A")]
    public async Task Empty_GUID_is_rejected_before_any_scope_read()
    { using var token = new CancellationTokenSource(); var store = new DispatchReadStoreSpy(); var error = await Assert.ThrowsAsync<ShipmentOperationException>(() => Read(store, [Guid.Empty], token.Token)); Assert.Equal("validation_error", error.Code); Assert.Equal("Request between zero and 50 valid order IDs.", error.Message); Assert.Empty(store.Calls); }
    [Fact, Trait("CaseId", "DISPATCH-READINESS-06"), Trait("Classification", "A")]
    public async Task Missing_or_out_of_scope_order_uses_the_same_forbidden_response()
    {
        using var token = new CancellationTokenSource(); var store = new DispatchReadStoreSpy(); store.ReadSnapshots.Add(Snapshot()); var other = Guid.Parse("cf100000-0000-0000-0000-000000000005");
        var error = await Assert.ThrowsAsync<ShipmentOperationException>(() => Read(store, [Id, other], token.Token)); Assert.Equal("forbidden", error.Code); Assert.Equal("You cannot view all requested order deliveries.", error.Message); Call(store, token.Token, Id, other);
    }
    [Fact, Trait("CaseId", "DISPATCH-READINESS-07"), Trait("Classification", "A")]
    public async Task Provider_failure_is_propagated_after_the_exact_scope_request()
    { using var token = new CancellationTokenSource(); var error = new IOException("readiness unavailable"); var store = new DispatchReadStoreSpy { Failure = error }; Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => Read(store, [Id], token.Token))); Call(store, token.Token, Id); }
    [Fact, Trait("CaseId", "DISPATCH-READINESS-08"), Trait("Classification", "B")]
    public async Task Empty_input_returns_no_rows_without_calling_the_provider()
    { using var token = new CancellationTokenSource(); var store = new DispatchReadStoreSpy(); Assert.Empty(await Read(store, [], token.Token)); Assert.Empty(store.Calls); }
    [Fact, Trait("CaseId", "DISPATCH-READINESS-09"), Trait("Classification", "B")]
    public async Task Exactly_50_orders_are_processed_and_no_missing_parts_are_invented()
    {
        using var token = new CancellationTokenSource(); var store = new DispatchReadStoreSpy(); var ids = Enumerable.Range(1, 50).Select(i => new Guid(i, 0, 0, new byte[8])).ToArray();
        for (var i = 0; i < ids.Length; i++) store.ReadSnapshots.Add(Snapshot(ids[i], $"DH-{i + 1:0000000000}", part: false));
        var rows = (await Read(store, ids, token.Token)).ToArray(); Assert.Equal(50, rows.Length); Assert.Equal(ids, rows.Select(r => r.SalesOrderId)); Assert.Equal("DH-0000000001", rows[0].OrderCode); Assert.Equal("DH-0000000050", rows[49].OrderCode); Assert.All(rows, r => Ready(r, false)); Call(store, token.Token, ids);
    }
    [Fact, Trait("CaseId", "DISPATCH-READINESS-10"), Trait("Classification", "B")]
    public async Task A_51st_requested_order_is_rejected_before_provider_access()
    { using var token = new CancellationTokenSource(); var store = new DispatchReadStoreSpy(); var ids = Enumerable.Range(1, 51).Select(i => new Guid(i, 0, 0, new byte[8])).ToArray(); var error = await Assert.ThrowsAsync<ShipmentOperationException>(() => Read(store, ids, token.Token)); Assert.Equal("validation_error", error.Code); Assert.Equal("Request between zero and 50 valid order IDs.", error.Message); Assert.Empty(store.Calls); }
}
