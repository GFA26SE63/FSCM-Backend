namespace FSCM.Application.Features.DeliveryWaves;

public sealed record BillingSummary(Guid Id, string FulfillmentStatus, string PaymentStatus,
    string? PurchaseOrderCode, decimal QuotedAmount, string QuoteStatus, decimal? DeliveryAmount = null);

public sealed record DeliveryBillingView(string? PurchaseOrderCode, string SalesOrderCode,
    string FulfillmentStatus, string PaymentStatus, string QuoteStatus, decimal QuotedAmount,
    decimal InvoicedAmount, decimal PaidAmount, decimal OutstandingAmount, decimal CreditAmount,
    DeliveryBillingLine[] Lines, DeliveryInvoiceView[] Invoices);

public sealed record DeliveryBillingLine(Guid WaveId, Guid ProductId, string Sku, decimal Quantity,
    string SourceKind, DateOnly? ProductionDate, DateOnly? ExpirationDate, DateOnly? DeliveryDate,
    decimal BaseUnitPrice, decimal? RemainingPercent, decimal CeilingUnitPrice, decimal ProjectedAmount,
    bool MlorEligible);

public sealed record DeliveryInvoiceView(Guid Id, string InvoiceCode, Guid ExecutionOrderId, string DocumentCode,
    DateTimeOffset IssuedAt, string Status, string PaymentMethod, string PaymentStatus, DateOnly? DueDate,
    decimal Amount, decimal PaidAmount, decimal OutstandingAmount, decimal CreditAmount, DeliveryInvoiceItemView[] Lines);

public sealed record DeliveryInvoiceItemView(Guid ProductId, string Sku, string BatchCode, decimal Quantity,
    decimal RemainingPercent, decimal CeilingUnitPrice, decimal ActualUnitPrice, decimal UnitPrice, decimal Amount)
{
    public string? ProductName { get; init; }
}

public static class DeliveryFulfillmentStatuses
{
    public static bool IsKnown(string status) =>
        status is "Planning" or "Scheduled" or "Processing" or "Delivering" or "PartiallyDelivered"
            or "Delivered" or "ShortClosed" or "Completed" or "Cancelled"
            or "AwaitingRetailerConfirmation" or "AwaitingPrepayment" or "AwaitingReceipt";
}
