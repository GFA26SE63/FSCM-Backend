namespace FSCM.Application.Features.Shipments;

/// <summary>
/// F92 shipment lifecycle for a (sales order, warehouse) delivery part.
/// WaitingToPick → Ready (picking issued) → Issued (stock issued at dispatch, F96)
/// → Delivering (F58 assignment active) → Received (retailer confirmed in full).
/// Exception is a terminal-pending state when a part cannot be completed as-is.
/// </summary>
public static class ShipmentStatuses
{
    public const string WaitingToPick = "WaitingToPick";
    public const string Ready = "Ready";
    public const string Issued = "Issued";
    public const string Delivering = "Delivering";
    public const string Received = "Received";
    public const string Exception = "Exception";
    public const string ClosedUndelivered = "ClosedUndelivered";
}

public sealed record ShipmentLineResult(
    Guid OrderLineId,
    int LineNumber,
    Guid ProductId,
    string Sku,
    string ProductName,
    Guid BatchId,
    string BatchCode,
    decimal Quantity,
    decimal UnitPrice,
    decimal NetAmount,
    decimal? ReceivedQuantity,
    decimal? DamagedQuantity,
    decimal? MissingQuantity);

/// <summary>F96: the warehouse confirms this part physically left, nothing more to supply.</summary>
public sealed record ConfirmShipmentIssueData(int ExpectedVersion);

/// <summary>
/// F93: why an order may or may not be issued yet, part by part.
///
/// An order is all or nothing at the door as well as in the plan: every warehouse part must be
/// picked and the payment condition met before any part leaves. Reporting the blocking parts by
/// name is the point - "not ready" without saying which warehouse sends someone to ask.
/// </summary>
/// <summary>
/// One warehouse's part of an order, as the readiness check reports it.
///
/// <see cref="ShipmentId"/> and <see cref="ShipmentCode"/> are null for a warehouse that is still
/// picking: a part is only created once that warehouse closes its sheet, and leaving such a
/// warehouse out of the list entirely is what let a half-picked order read as ready.
/// </summary>
public sealed record ShipmentReadinessPartResult(
    Guid? ShipmentId,
    string? ShipmentCode,
    Guid WarehouseId,
    string WarehouseCode,
    string Status,
    string? ExceptionReason,
    bool RequiresDeliveryFollowup = false,
    Guid? PickingListId = null,
    int BackorderPart = 0);

public sealed record OrderShipmentReadinessResult(
    Guid SalesOrderId,
    string OrderCode,
    bool IsReady,
    bool PaymentSettled,
    bool HasException,
    IReadOnlyCollection<string> BlockingReasons,
    IReadOnlyCollection<ShipmentReadinessPartResult> Parts)
{
    /// <summary>One dispatch per order; every expected warehouse remains represented in Parts.</summary>
    public string DispatchStatus => Parts.Count == 0 ? "WaitingToPick"
        : Parts.Any(part => part.Status == ShipmentStatuses.Exception) ? "Exception"
        : Parts.All(part => part.Status is ShipmentStatuses.Received or ShipmentStatuses.ClosedUndelivered) ? "Delivered"
        : Parts.Any(part => part.Status is ShipmentStatuses.Delivering or ShipmentStatuses.Received) ? "Delivering"
        : Parts.All(part => part.Status == ShipmentStatuses.Issued) ? "AwaitingAssignment"
        : Parts.Any(part => part.Status == ShipmentStatuses.WaitingToPick) ? "WaitingToPick"
        : "Preparing";

    // Receipt discrepancies belong to their own workflow; they do not keep
    // transport dispatch open. A picking exception without a trip is not done.
    public bool IsHistory => Parts.Count > 0 && Parts.All(part =>
        part.Status is ShipmentStatuses.Received or ShipmentStatuses.ClosedUndelivered ||
        (part.ShipmentId.HasValue && part.Status == ShipmentStatuses.Exception && !part.RequiresDeliveryFollowup));
}

public sealed record ConfirmShipmentReceiptLineData(
    Guid OrderLineId,
    Guid BatchId,
    decimal ReceivedQuantity,
    decimal DamagedQuantity);

public sealed record ConfirmShipmentReceiptData(
    IReadOnlyCollection<string> QrCodes,
    IReadOnlyCollection<ConfirmShipmentReceiptLineData> Lines,
    int ExpectedVersion,
    string? Note,
    PodInspectionData? Inspection = null);

public sealed record PodInspectionData(IReadOnlyCollection<string> DamagedQrCodes, string? GoodsCustody, string Reason);
public sealed record ReceiptCartonOption(string QrCode, Guid OrderLineId, Guid BatchId, string Sku, decimal Quantity);
public sealed record ReceiptInspectionOptions(bool UsesReceiptInvoice, IReadOnlyCollection<ReceiptCartonOption> Cartons);

public sealed record ShipmentReceiptLineResult(
    Guid OrderLineId,
    Guid BatchId,
    decimal ExpectedQuantity,
    decimal ReceivedQuantity,
    decimal DamagedQuantity,
    decimal MissingQuantity);

public sealed record ShipmentReceiptResult(
    Guid Id,
    string Status,
    DateTimeOffset ConfirmedAt,
    string? Note,
    IReadOnlyCollection<string> QrCodes,
    IReadOnlyCollection<ShipmentReceiptLineResult> Lines);

public sealed record ShipmentResult(
    Guid Id,
    Guid OrderId,
    string OrderCode,
    Guid WarehouseId,
    string WarehouseCode,
    string WarehouseName,
    Guid PickingListId,
    string PickingCode,
    string ShipmentCode,
    string Status,
    decimal TotalQuantity,
    decimal ReceivedQuantity,
    Guid? DriverId,
    string? DriverCode,
    string? DriverName,
    string? DriverPhone,
    string? DriverLicenseNumber,
    Guid? VehicleId,
    string? PlateNumber,
    string? VehicleType,
    DateTimeOffset? AssignedAt,
    DateTimeOffset? ReadyAt,
    DateTimeOffset? IssuedAt,
    DateTimeOffset? DispatchedAt,
    DateTimeOffset? ReceivedAt,
    string? ExceptionReason,
    int Version,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    IReadOnlyCollection<ShipmentLineResult> Lines,
    ShipmentReceiptResult? Receipt,
    // Only filled on the retailer delivery view while the admin demo fast-scan switch is on.
    IReadOnlyCollection<string>? DemoQrCodes = null)
{
    public DeliveryOutcomeSummary? DeliveryOutcome { get; init; }
    public int BackorderPart { get; init; }
    public decimal? RetryQuantity { get; init; }
    public DeliveryWarehouseReturnSummary? WarehouseReturn { get; init; }
    public DeliveryWarehouseReturnSummary? LossDocument { get; init; }
    public Guid? ReplacementCaseId { get; init; }
    public DeliveryLossReport? LossReport { get; init; }
    public Guid? RetryOfShipmentId { get; init; }
    public decimal? RedeliveryRemainingQuantity { get; init; }
    public bool RedeliveryActive { get; init; }
}
public sealed record DeliveryLossReport(string? Reason, string? Evidence, string[] QrCodes);

public sealed record DeliveryWarehouseReturnSummary(Guid Id, Guid ShipmentId, string Code, string Status, decimal ReceivedQuantity,
    int Version, DateTimeOffset? PostedAt, DateTimeOffset? SettlementAt, decimal DebtOffsetAmount, decimal RefundAmount, Guid? RefundId,
    string SourceKind = "Delivery", decimal ExpectedQuantity = 0);

public sealed record RecordDeliveryOutcomeData(
    Guid AttemptId, int ExpectedVersion, string Reason, string? Evidence,
    IReadOnlyCollection<string>? AcceptedQrCodes,
    IReadOnlyCollection<string>? OnVehicleQrCodes,
    IReadOnlyCollection<string>? MissingQrCodes,
    bool RemainingOnVehicle);

public sealed record DeliveryOutcomeSummary(
    Guid AttemptId, DateTimeOffset RecordedAt, string Reason, decimal OnVehicleQuantity, decimal MissingQuantity,
    DateTimeOffset? ScheduledRetryAt = null);

public sealed record ScheduleDeliveryRetryData(int ExpectedVersion, DateTimeOffset ScheduledAt);

public sealed record FlagShipmentExceptionData(string Reason, int ExpectedVersion);

public sealed record AssignShipmentData(Guid? DriverId, Guid? VehicleId, int ExpectedVersion, string? Reason = null);

public sealed record BusyTransportResult(IReadOnlyCollection<Guid> DriverIds, IReadOnlyCollection<Guid> VehicleIds);

public sealed record DispatchShipmentData(int ExpectedVersion);

/// <summary>F60 payment-status summary shown alongside a retailer's order delivery view.</summary>
public sealed record OrderPaymentStatusResult(
    string Method,
    string Status,
    decimal Amount,
    decimal AdjustedAmount,
    decimal ConfirmedAmount,
    decimal OutstandingAmount,
    DateOnly? DueDate,
    int DaysOverdue);

/// <summary>
/// F60: the retailer-facing delivery view of one order — its per-warehouse shipments (with the
/// assigned driver/vehicle from F58) plus the payment status. Prices on the shipment lines are the
/// locked per-batch amounts; nothing is recomputed from current discount tables.
/// </summary>
public sealed record RetailerOrderDeliveryResult(
    Guid OrderId,
    string OrderCode,
    IReadOnlyCollection<ShipmentResult> Shipments,
    OrderPaymentStatusResult? Payment);

/// <summary>F92: an operator settles a shipment exception (the reason is required).</summary>
public sealed record ResolveShipmentExceptionData(string Reason, int ExpectedVersion);
