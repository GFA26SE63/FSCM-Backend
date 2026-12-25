namespace FSCM.Application.Features.DeliveryWaves;

public sealed record ReceiptInvoiceRead
{
    public Guid Id { get; init; }
    public string InvoiceCode { get; init; } = "";
    public Guid SalesOrderId { get; init; }
    public string SalesOrderCode { get; init; } = "";
    public Guid PurchaseOrderId { get; init; }
    public string PurchaseOrderCode { get; init; } = "";
    public Guid ExecutionOrderId { get; init; }
    public string DocumentCode { get; init; } = "";
    public string RetailerCode { get; init; } = "";
    public string RetailerName { get; init; } = "";
    public DateTimeOffset IssuedAt { get; init; }
    public string PaymentMethod { get; init; } = "";
    public string PaymentStatus { get; init; } = "";
    public decimal Amount { get; init; }
    public decimal AdjustedObligation { get; init; }
    public decimal PaidAmount { get; init; }
}

public sealed record InvoicePrintDocument(ReceiptInvoiceRead Header, DeliveryInvoiceItemView[] Lines)
{
    public string? DeliveryAddress { get; init; }
    public int CreditTermDays { get; init; }
    public DateOnly? DueDate { get; init; }
    public DateTimeOffset ReadAt { get; init; }
}
