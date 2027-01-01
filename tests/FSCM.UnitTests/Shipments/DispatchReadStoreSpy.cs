using FSCM.Application.Features.Shipments;
using FSCM.Domain.Entities;
namespace FSCM.UnitTests.Shipments;

internal sealed class DispatchReadStoreSpy : IShipmentDispatchReadStore
{
    internal readonly List<(string Method, object Input, Guid? Actor, string? Role, object? Query, CancellationToken Token)> Calls = [];
    internal IOException? Failure;
    internal DeliveryDispatchPage? DeliveryResult;
    internal TransferDispatchPage? TransferResult;
    internal List<ShipmentReadinessSnapshot> ReadSnapshots { get; } = [];
    public Task<DeliveryDispatchPage> PageAsync(DeliveryDispatchPageInput input, Guid actor, string role, CancellationToken ct)
    { Calls.Add(("Delivery", input, actor, role, null, ct)); if (Failure is not null) throw Failure; DeliveryResult = new([], 0, input.Page); return Task.FromResult(DeliveryResult!); }
    public Task<TransferDispatchPage> TransferPageAsync(TransferDispatchPageInput input, IQueryable<WarehouseTransfer> transfers, CancellationToken ct)
    { Calls.Add(("Transfer", input, null, null, transfers, ct)); if (Failure is not null) throw Failure; TransferResult = new([], 0, input.Page); return Task.FromResult(TransferResult!); }
    public Task<IReadOnlyCollection<DispatchPickingRead>> ListPickingAsync(Guid actor, string role, CancellationToken ct, Guid? orderId = null) => throw new InvalidOperationException("Page must not read picking.");
    public Task<IReadOnlyCollection<ShipmentReadinessSnapshot>> ReadAsync(Guid[] ids, Guid actor, string role, CancellationToken ct)
    { Calls.Add(("Readiness", ids, actor, role, null, ct)); if (Failure is not null) throw Failure; return Task.FromResult<IReadOnlyCollection<ShipmentReadinessSnapshot>>(ReadSnapshots.Where(row => ids.Contains(row.Order.Id)).ToArray()); }
}
