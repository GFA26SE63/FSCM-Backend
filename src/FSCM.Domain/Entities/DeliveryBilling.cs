namespace FSCM.Domain.Entities;

// Only new demand orders opt in. Legacy POs, payments and shipments stay on their original path.
public sealed class DeliveryBillingAgreement
{
    public Guid SalesOrderId { get; set; }
    public Guid? PurchaseOrderId { get; set; }
    public int? OfferedRevision { get; set; }
    public int? AcceptedRevision { get; set; }
}

public sealed class DeliveryBillingRevision
{
    public Guid SalesOrderId { get; set; }
    public int Revision { get; set; }
    public string PricesJson { get; set; } = "[]";
    public DateTimeOffset OfferedAt { get; set; }
    public DateTimeOffset? AcceptedAt { get; set; }
    public Guid? AcceptedBy { get; set; }
}

// An internal invoice settles one execution against its existing payment ledger.
public sealed class DeliveryInvoice
{
    public Guid Id { get; set; }
    public string InvoiceCode { get; set; } = "";
    public Guid SalesOrderId { get; set; }
    public Guid ExecutionOrderId { get; set; }
    public Guid PurchaseOrderId { get; set; }
    public Guid PaymentId { get; set; }
    public DateTimeOffset IssuedAt { get; set; }
    public decimal Amount { get; set; }
    public List<DeliveryInvoiceLine> Lines { get; set; } = [];
}

public sealed class DeliveryInvoiceLine
{
    public Guid Id { get; set; }
    public Guid InvoiceId { get; set; }
    public Guid? ReceiptConfirmationId { get; set; }
    public Guid ShipmentId { get; set; }
    public Guid SalesOrderLineId { get; set; }
    public Guid WaveLineId { get; set; }
    public Guid ProductId { get; set; }
    public Guid BatchId { get; set; }
    public string Sku { get; set; } = "";
    public string BatchCode { get; set; } = "";
    public decimal Quantity { get; set; }
    public decimal RemainingPercent { get; set; }
    public decimal CeilingUnitPrice { get; set; }
    public decimal ActualUnitPrice { get; set; }
    public decimal UnitPrice { get; set; }
    public decimal Amount { get; set; }
}
