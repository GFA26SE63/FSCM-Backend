using FSCM.Application.Features.Deliveries;
using FSCM.Domain.Entities;
namespace FSCM.UnitTests.Deliveries;
internal sealed partial class TransportStore : IDeliveryStore
{
    public Task<IReadOnlyCollection<Driver>> ListDriversAsync(bool includeInactive, CancellationToken cancellationToken) => throw new InvalidOperationException("Unexpected transport dependency: ListDriversAsync.");
    public Task<IReadOnlyCollection<Vehicle>> ListVehiclesAsync(bool includeInactive, CancellationToken cancellationToken) => throw new InvalidOperationException("Unexpected transport dependency: ListVehiclesAsync.");
    public Task<Driver?> FindDriverAsync(Guid id, CancellationToken cancellationToken) => throw new InvalidOperationException("Unexpected transport dependency: FindDriverAsync.");
    public Task<Vehicle?> FindVehicleAsync(Guid id, CancellationToken cancellationToken) => throw new InvalidOperationException("Unexpected transport dependency: FindVehicleAsync.");
    public Task<DeliveryOrderView?> FindOrderAsync(Guid orderId, bool forUpdate, CancellationToken cancellationToken) => throw new InvalidOperationException("Unexpected transport dependency: FindOrderAsync.");
    public Task<IReadOnlyCollection<DeliveryLabelView>> ListOrderLabelsAsync(
        Guid orderId, bool forUpdate, CancellationToken cancellationToken) => throw new InvalidOperationException("Unexpected transport dependency: ListOrderLabelsAsync.");
    public Task<IReadOnlyCollection<DeliveryInventoryIssue>> ListOrderInventoryIssuesAsync(
        Guid orderId, CancellationToken cancellationToken) => throw new InvalidOperationException("Unexpected transport dependency: ListOrderInventoryIssuesAsync.");
    public Task<DeliveryView?> FindByOperationKeyAsync(string operationKey, CancellationToken cancellationToken) => throw new InvalidOperationException("Unexpected transport dependency: FindByOperationKeyAsync.");
    public Task<DeliveryView?> FindByReceiptOperationKeyAsync(string operationKey, CancellationToken cancellationToken) => throw new InvalidOperationException("Unexpected transport dependency: FindByReceiptOperationKeyAsync.");
    public void AddDelivery(Delivery delivery) => throw new InvalidOperationException("Unexpected transport dependency: AddDelivery.");
    public void AddReceipt(ReceiptConfirmation receipt) => throw new InvalidOperationException("Unexpected transport dependency: AddReceipt.");
    public void AddReceiptItem(ReceiptConfirmationItem item) => throw new InvalidOperationException("Unexpected transport dependency: AddReceiptItem.");
    public void AddLabelEvent(QrLabelEvent labelEvent) => throw new InvalidOperationException("Unexpected transport dependency: AddLabelEvent.");
    public void AddOrderHistory(OrderStatusHistory history) => throw new InvalidOperationException("Unexpected transport dependency: AddOrderHistory.");
    public Task ExecuteInTransactionAsync(Func<CancellationToken, Task> operation, CancellationToken cancellationToken) => throw new InvalidOperationException("Unexpected transport dependency: ExecuteInTransactionAsync.");
    public void ClearTracking() => throw new InvalidOperationException("Unexpected transport dependency: ClearTracking.");
}
