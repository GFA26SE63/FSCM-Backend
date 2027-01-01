using FSCM.Application.Features.Shipments;
using FSCM.Application.Features.Orders;
using FSCM.Application.Features.Storage;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;
using static FSCM.UnitTests.Shipments.ShipmentFixture;
namespace FSCM.UnitTests.Shipments;

[Trait("ProductionMethod", "ShipmentService.ConfirmReceiptAsync(Guid id, ConfirmShipmentReceiptData data, string operationKey, Guid retailerUserId, string actorRole, CancellationToken cancellationToken, IReadOnlyCollection<ImageUpload>? photos = null)")]
public sealed class ShipmentReceiptTests
{
    private static ShipmentFixture Ready()
    {
        var f = new ShipmentFixture(); f.Row.Status = ShipmentStatuses.Delivering; f.Row.DispatchedAt = Now.AddHours(-1); f.Order.Status = OrderStatuses.Delivering;
        f.Store.Siblings.Add(new() { Id = Guid.NewGuid(), SalesOrderId = OrderId, WarehouseId = Guid.NewGuid(), ShipmentCode = "GH-00001001", Status = ShipmentStatuses.Delivering, TotalQuantity = 5, DispatchedAt = Now.AddHours(-1) });
        f.Store.Labels.Add(new(new() { Id = Guid.Parse("b3000000-0000-0000-0000-000000000012"), BatchId = BatchId, CurrentWarehouseId = WarehouseId, QrCode = "QR01", Quantity = 10, Status = "InTransit", Version = 4, GeneratedAt = Now.AddDays(-1), UpdatedAt = Now.AddHours(-1) }, BatchId)); return f;
    }
    private static Task<ShipmentResult> Receive(ShipmentFixture f, decimal received = 10, decimal damaged = 0, int version = 2, string key = " receipt-01 ", string qr = " qr01 ")
        => f.Service.ConfirmReceiptAsync(Id, new([qr], [new(LineId, BatchId, received, damaged)], version, " received "), key, Actor, SystemRoles.Retailer, f.Token);
    private static void Received(ShipmentFixture f, ShipmentResult result, decimal damage = 0, string key = "receipt-01")
    {
        var status = damage == 0 ? ShipmentStatuses.Received : ShipmentStatuses.Exception;
        Assert.Equal(status, result.Status); Assert.Equal(3, result.Version); Assert.Equal(10m, result.ReceivedQuantity); Assert.Equal(Now, result.ReceivedAt);
        Assert.Equal(damage == 0 ? null : "Có số lượng thiếu hoặc hư hỏng khi nhà bán lẻ nhận hàng.", result.ExceptionReason);
        var receipt = Assert.Single(f.Store.Receipts); Assert.Equal(Id, receipt.ShipmentId); Assert.Equal(OrderId, receipt.SalesOrderId); Assert.Equal(Actor, receipt.ConfirmedByRetailerUserId); Assert.Equal(key, receipt.OperationKey); Assert.Equal("received", receipt.Note); Assert.Equal(Now, receipt.ConfirmedAt); Assert.Equal(Now, receipt.CreatedAt);
        Assert.Equal(damage == 0 ? "Confirmed" : "Exception", receipt.Status);
        var item = Assert.Single(f.Store.ReceiptLines); Assert.Equal(receipt.Id, item.ReceiptConfirmationId); Assert.Equal(LineId, item.SalesOrderLineId); Assert.Equal(BatchId, item.BatchId); Assert.Equal(10m, item.ExpectedQuantity); Assert.Equal(10m, item.ReceivedQuantity); Assert.Equal(damage, item.DamagedQuantity); Assert.Equal(0m, item.MissingQuantity); Assert.Equal(Now, item.ScannedAt);
        var label = Assert.Single(f.Store.Labels).Label; Assert.Equal("Delivered", label.Status); Assert.Equal(5, label.Version); Assert.Equal(Now, label.UpdatedAt);
        var scan = Assert.Single(f.Store.ReceiptLabels); Assert.Equal(label.Id, scan.BatchQrLabelId); Assert.Equal(receipt.Id, scan.ReceiptConfirmationId); Assert.Equal(Now, scan.ScannedAt); Assert.Equal(label.Id, item.BatchQrLabelId);
        var ev = Assert.Single(f.Store.LabelEvents); Assert.Equal($"shipment-receipt:{key}:1", ev.OperationKey); Assert.Equal("RetailerReceived", ev.EventType); Assert.Equal("InTransit", ev.FromStatus); Assert.Equal("Delivered", ev.ToStatus); Assert.Equal(10m, ev.Quantity); Assert.Equal(Actor, ev.PerformedByUserId); Assert.Equal(Now, ev.OccurredAt); Assert.Equal("DH-0000000001", ev.ReferenceCode);
        var response = Assert.IsType<ShipmentReceiptResult>(result.Receipt); Assert.Equal(receipt.Id, response.Id); Assert.Equal(receipt.Status, response.Status); Assert.Equal(new[] { "QR01" }, response.QrCodes); Assert.Equal(new ShipmentReceiptLineResult(LineId, BatchId, 10, 10, damage, 0), Assert.Single(response.Lines));
        Assert.Equal(OrderStatuses.Delivering, f.Order.Status); Assert.Equal(3, f.Order.Version); Assert.Empty(f.Store.History); Assert.Empty(f.Store.InventoryTransactions);
        Assert.Equal(1, f.Store.Saves); Assert.Equal(1, f.Store.Transactions); Assert.Equal(1, f.Store.Clears); f.Tokens();
    }
    private static async Task Rejected(ShipmentFixture f, Func<Task> action, string code, string message)
    {
        await f.Error(action, code, message, 1); Assert.Empty(f.Store.Receipts); Assert.Empty(f.Store.ReceiptLines); Assert.Empty(f.Store.ReceiptLabels); Assert.Empty(f.Store.LabelEvents); Assert.Equal("InTransit", f.Store.Labels[0].Label.Status); Assert.Equal(4, f.Store.Labels[0].Label.Version);
    }
    [Fact, Trait("CaseId", "SHIPMENT-RECEIPT-01"), Trait("Classification", "N")]
    public async Task Receiving_all_scanned_cartons_stores_the_normalized_receipt()
    {
        using var f = Ready(); Received(f, await Receive(f)); Assert.Equal("c0cdd956c62aa3b93aa7cd17cea6a9829d0c47abbb19ebd58b96e9814a043646", f.Store.Receipts[0].RequestHash);
    }

    [Fact, Trait("CaseId", "SHIPMENT-RECEIPT-02"), Trait("Classification", "N")]
    public async Task Damaged_received_cartons_record_an_exception_without_losing_delivery_evidence()
    {
        using var f = Ready(); Received(f, await Receive(f, damaged: 2), 2); Assert.Equal("e41e02db0346a4b58a50bc22662a356264662a944969e42784668f3ef2b69b98", f.Store.Receipts[0].RequestHash);
    }

    [Fact, Trait("CaseId", "SHIPMENT-RECEIPT-03"), Trait("Classification", "A")]
    public async Task Retailer_outside_the_order_scope_cannot_confirm()
    {
        using var f = Ready(); f.Store.ScopedAccess = false; await Rejected(f, () => Receive(f), "forbidden", "You cannot confirm this shipment receipt.");
    }

    [Fact, Trait("CaseId", "SHIPMENT-RECEIPT-04"), Trait("Classification", "A")]
    public async Task An_issued_part_has_not_been_dispatched_yet()
    {
        using var f = Ready(); f.Row.Status = ShipmentStatuses.Issued; await Rejected(f, () => Receive(f), "conflict", "Only a dispatched shipment can be received.");
    }

    [Fact, Trait("CaseId", "SHIPMENT-RECEIPT-05"), Trait("Classification", "A")]
    public async Task Stale_version_prevents_receipt_creation()
    {
        using var f = Ready(); await Rejected(f, () => Receive(f, version: 1), "conflict", "Shipment version is 2; refresh and retry.");
    }

    [Fact, Trait("CaseId", "SHIPMENT-RECEIPT-06"), Trait("Classification", "A")]
    public async Task Unknown_QR_code_cannot_be_attached_to_the_receipt()
    {
        using var f = Ready(); await Rejected(f, () => Receive(f, qr: "QR-OTHER"), "validation_error", "Every scanned QR label must belong to this shipment.");
    }

    [Fact, Trait("CaseId", "SHIPMENT-RECEIPT-07"), Trait("Classification", "A")]
    public async Task Damage_exceeding_received_quantity_is_rejected()
    {
        using var f = Ready(); await Rejected(f, () => Receive(f, received: 5, damaged: 6), "validation_error", "Receipt quantities must satisfy 0 <= damaged <= received <= issued.");
    }

    [Fact, Trait("CaseId", "SHIPMENT-RECEIPT-08"), Trait("Classification", "B")]
    public async Task Received_quantity_one_carton_above_issued_is_rejected()
    {
        using var f = Ready(); await Rejected(f, () => Receive(f, received: 11), "validation_error", "Receipt quantities must satisfy 0 <= damaged <= received <= issued.");
    }

    [Fact, Trait("CaseId", "SHIPMENT-RECEIPT-09"), Trait("Classification", "B")]
    public async Task An_eighty_character_operation_key_is_preserved()
    {
        using var f = Ready(); var key = new string('k', 80); Received(f, await Receive(f, key: key), key: key);
    }

    [Fact, Trait("CaseId", "SHIPMENT-RECEIPT-10"), Trait("Classification", "B")]
    public async Task Every_received_carton_may_be_recorded_as_damaged()
    {
        using var f = Ready(); Received(f, await Receive(f, damaged: 10), 10);
    }

}
