using FSCM.Application.Features.Shipments;
using FSCM.Domain.Entities;
namespace FSCM.UnitTests.Shipments;
internal sealed partial class ShipmentCaseStore
{
    internal bool ReceiptInvoice;
    internal List<ReceiptConfirmation> Receipts { get; } = [];
    internal List<ReceiptConfirmationItem> ReceiptLines { get; } = [];
    internal List<ReceiptConfirmationQrLabel> ReceiptLabels { get; } = [];
    public Task<ShipmentView?> FindByReceiptOperationKeyAsync(string operationKey, CancellationToken ct)
    { Call(nameof(FindByReceiptOperationKeyAsync), operationKey, ct); return Task.FromResult(View?.Receipt?.Receipt.OperationKey == operationKey ? View : null); }
    public Task<bool> UsesReceiptInvoiceAsync(Guid orderId, CancellationToken ct)
    { Call(nameof(UsesReceiptInvoiceAsync), orderId, ct); return Task.FromResult(ReceiptInvoice); }
    public void AddReceipt(ReceiptConfirmation receipt) => Receipts.Add(receipt);
    public void AddReceiptLine(ReceiptConfirmationItem line) => ReceiptLines.Add(line);
    public void AddReceiptQrLabel(ReceiptConfirmationQrLabel label) => ReceiptLabels.Add(label);
    private void LoadStoredReceipt()
    {
        if (View is null || Saves == 0 || Receipts.SingleOrDefault(r => r.ShipmentId == View.Shipment.Id) is not { } receipt) return;
        var items = ReceiptLines.Where(l => l.ReceiptConfirmationId == receipt.Id).ToArray();
        var codes = ReceiptLabels.Where(l => l.ReceiptConfirmationId == receipt.Id).Select(l => Labels.Single(x => x.Label.Id == l.BatchQrLabelId).Label.QrCode).ToArray();
        View = View with { Receipt = new(receipt, items, codes), Lines = View.Lines.Select(l =>
            items.SingleOrDefault(i => i.SalesOrderLineId == l.OrderLineId && i.BatchId == l.BatchId) is { } item
                ? l with { ReceivedQuantity = item.ReceivedQuantity, DamagedQuantity = item.DamagedQuantity, MissingQuantity = item.MissingQuantity } : l).ToArray() };
    }
}
