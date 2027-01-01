using FSCM.Application.Features.Shipments;
using FSCM.Domain.Entities;
namespace FSCM.UnitTests.Shipments;
internal sealed partial class ShipmentCaseStore
{
    internal bool DocumentControlled;
    internal List<ShipmentIssueRow> IssueRows { get; } = [];
    internal List<InventoryTransaction> InventoryTransactions { get; } = [];
    public Task<bool> IsDocumentControlledPickingAsync(Guid pickingListId, CancellationToken ct)
    { Call(nameof(IsDocumentControlledPickingAsync), pickingListId, ct); return Task.FromResult(DocumentControlled); }
    public Task<IReadOnlyCollection<ShipmentIssueRow>> ListIssuableAsync(Guid shipmentId, CancellationToken ct)
    { Call(nameof(ListIssuableAsync), shipmentId, ct); return Task.FromResult<IReadOnlyCollection<ShipmentIssueRow>>(View?.Shipment.Id == shipmentId ? IssueRows.ToArray() : []); }
    public void AddInventoryTransaction(InventoryTransaction item) => InventoryTransactions.Add(item);
}
