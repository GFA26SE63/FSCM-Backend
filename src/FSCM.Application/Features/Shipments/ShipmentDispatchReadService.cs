using FSCM.Domain.Entities;

namespace FSCM.Application.Features.Shipments;

public sealed record DispatchPickingItem(string Sku, string ProductName, decimal RequestedQuantity);
public sealed record DispatchPickingRead(Guid Id, Guid OrderId, Guid WarehouseId, IReadOnlyCollection<DispatchPickingItem> Items);
public sealed record ShipmentReadinessSnapshot(SalesOrder Order,
    IReadOnlyCollection<ShipmentReadinessPartResult> Parts,
    IReadOnlyCollection<ExpectedWarehousePart> Expected, string? PaymentStatus);

public enum DeliveryDispatchFilter { Held, Ready, Left, Delivering, Received, Exception, ClosedUndelivered }

public sealed record DeliveryDispatchPageInput(bool History, int Page = 1, int Size = 10,
    bool Oldest = false, string? Search = null, Guid? WarehouseId = null, Guid? RegionId = null,
    DeliveryDispatchFilter? Status = null);

public sealed record DeliveryDispatchRow(Guid ShipmentId, string ShipmentCode, Guid OrderId, string OrderCode,
    DateTimeOffset OrderCreatedAt, string WarehouseName, string Status, DateTimeOffset? AssignedAt);

public sealed record DeliveryDispatchPage(IReadOnlyList<DeliveryDispatchRow> Rows, int TotalCount, int Page);

public enum TransferDispatchFilter { Requested, Approved, Assigned, InTransit, DeliveryFailed, Received, Rejected }

public sealed record TransferDispatchPageInput(bool History, int Page = 1, int Size = 10,
    bool Oldest = false, string? Search = null, Guid? SourceWarehouseId = null, Guid? DestinationWarehouseId = null,
    Guid? SourceRegionId = null, Guid? DestinationRegionId = null, TransferDispatchFilter? Status = null);

public sealed record TransferDispatchRow(Guid Id, Guid? SourceIssueDocumentId, string TransferCode,
    Guid SourceWarehouseId, Guid DestinationWarehouseId, string Status, int Version, DateTimeOffset RequestedAt,
    DateTimeOffset? AssignedAt, DateTimeOffset? ReceivedAt, string? DriverNameSnapshot, string? PlateNumberSnapshot);

public sealed record TransferDispatchPage(IReadOnlyList<TransferDispatchRow> Rows, int TotalCount, int Page);

public interface IShipmentDispatchReadStore
{
    Task<IReadOnlyCollection<DispatchPickingRead>> ListPickingAsync(Guid actor, string role, CancellationToken ct, Guid? orderId = null);
    Task<TransferDispatchPage> TransferPageAsync(TransferDispatchPageInput input, IQueryable<WarehouseTransfer> transfers, CancellationToken ct);
    Task<DeliveryDispatchPage> PageAsync(DeliveryDispatchPageInput input, Guid actor, string role, CancellationToken ct);
    Task<IReadOnlyCollection<ShipmentReadinessSnapshot>> ReadAsync(Guid[] orderIds, Guid actor, string role, CancellationToken ct);
}

public sealed class ShipmentDispatchReadService(IShipmentDispatchReadStore store)
{
    public Task<IReadOnlyCollection<DispatchPickingRead>> ListPickingAsync(Guid actor, string role, CancellationToken ct, Guid? orderId = null) =>
        store.ListPickingAsync(actor, role, ct, orderId);

    public Task<DeliveryDispatchPage> PageAsync(DeliveryDispatchPageInput input, Guid actor, string role, CancellationToken ct)
    {
        if (input.Page < 1 || input.Size is < 1 or > 50 || input.Search?.Length > 200)
            throw ShipmentOperationException.Validation("Invalid delivery dispatch page or search.");
        return store.PageAsync(input, actor, role, ct);
    }

    public Task<TransferDispatchPage> TransferPageAsync(TransferDispatchPageInput input, IQueryable<WarehouseTransfer> transfers, CancellationToken ct)
    {
        if (input.Page < 1 || input.Size is < 1 or > 50 || input.Search?.Length > 200)
            throw ShipmentOperationException.Validation("Invalid transfer dispatch page or search.");
        return store.TransferPageAsync(input, transfers, ct);
    }

    public async Task<IReadOnlyCollection<OrderShipmentReadinessResult>> ReadAsync(Guid[] orderIds, Guid actor, string role, CancellationToken ct)
    {
        if (orderIds.Length > 50 || orderIds.Contains(Guid.Empty))
            throw ShipmentOperationException.Validation("Request between zero and 50 valid order IDs.");
        var ids = orderIds.Distinct().ToArray();
        if (ids.Length == 0) return [];
        var snapshots = await store.ReadAsync(ids, actor, role, ct);
        // Do not leak which requested IDs exist outside the caller's resource scope.
        if (snapshots.Count != ids.Length)
            throw ShipmentOperationException.Forbidden("You cannot view all requested order deliveries.");
        return snapshots.Select(row => ShipmentService.ComposeReadiness(row.Order, row.Parts, row.Expected,
            ShipmentService.IsPaymentSettled(row.Order, row.PaymentStatus))).ToArray();
    }
}
