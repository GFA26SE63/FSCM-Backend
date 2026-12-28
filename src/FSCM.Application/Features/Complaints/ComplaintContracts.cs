using FSCM.Domain.Entities;
using System.Text.Json.Serialization;

namespace FSCM.Application.Features.Complaints;

public sealed record ComplaintOrderOption(Guid Id, string OrderCode, string Status, string? PaymentMethod);

public sealed record CreateComplaintData(string OrderCode, string Sku, string LabelCode,
    decimal ActualQuantity, string? Note, string? EvidenceUrl,
    Guid? ShipmentId = null, Guid? AllocationPlanPriceId = null, Guid? AllocationId = null,
    string? IssueType = null, string RequestType = "Complaint", string SettlementMethod = "DebtOffset",
    decimal? AffectedQuantity = null, bool RequiresCollection = false, Guid? RequestId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string[]? CartonCodes = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ReasonCode = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? RequestedHandling = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? ReasonVersion = null);
public sealed record ResolveComplaintData(string Result, bool Approved = true,
    decimal? ApprovedQuantity = null, string? SettlementMethod = null, int? ExpectedVersion = null,
    bool WaivePhysicalHandling = false, string? WaiverReason = null, string? ResolutionType = null);
public sealed record CompleteRequestHandlingData(int ExpectedVersion, decimal ActualQuantity,
    DateTimeOffset CompletedAt, string Note, string EvidenceReference);
public sealed record ReturnHandlingDocumentResult(Guid Id, string Code, string Kind, string Status,
    decimal ApprovedQuantity, decimal? ActualQuantity, DateTimeOffset? CompletedAt, string? Note, string? EvidenceReference);
public sealed record PendingComplaintHandling(Guid Id, Guid ActorId, int Version, Guid? WarehouseReceiptId,
    string? WarehouseReceiptCode, decimal? ActualQuantity, DateTimeOffset? PostedAt);

public sealed record ComplaintTarget(Guid ShipmentId, string ShipmentCode, Guid AllocationId,
    string Sku, string ProductName, string BatchCode, string LabelCode, decimal ExpectedQuantity,
    decimal ReceivedQuantity = 0, decimal RemainingClaimableQuantity = 0, decimal RemainingReturnableQuantity = 0,
    DateTimeOffset? ClaimDeadline = null, bool IsRedelivery = false)
{
    public IReadOnlyCollection<string> CartonCodes { get; init; } = [];
    public bool AllowsManualQuantity { get; init; }
}

/// <summary>One evidence image of a complaint. <see cref="Url"/> is a short-lived read SAS URL.</summary>
public sealed record ComplaintEvidenceResult(
    Guid Id, string FileName, string ContentType, string Url, DateTimeOffset UploadedAt);
public sealed record ComplaintResult(Guid Id, string Code, string OrderCode, string RetailerCode,
    string RetailerName, string Sku, string ProductName, decimal ExpectedQuantity,
    decimal ActualQuantity, string IssueType, string Status, string? LabelCode,
    string? Note, string? EvidenceUrl, DateTimeOffset CreatedAt, string? Response,
    Guid? ShipmentId = null, Guid? AllocationPlanPriceId = null, decimal FinalUnitPrice = 0,
    decimal AdjustmentAmount = 0, Guid SalesOrderId = default, Guid? AllocationId = null,
    bool FinancialAdjustmentApplied = false, string? ResolutionType = null,
    string ReviewStatus = "", string? EvidenceRequestReason = null)
{
    /// <summary>Latest upload after the latest evidence request; null while that request is unanswered.</summary>
    public DateTimeOffset? EvidenceSuppliedAt { get; init; }
    public string Origin { get; init; } = "AfterReceipt";
    public string? GoodsCustody { get; init; }
    public Guid? RootSalesOrderId { get; init; }
    public string RequestType { get; init; } = "Complaint";
    public string? ReasonCode { get; init; }
    public string? ReasonName { get; init; }
    public string? RequestedHandling { get; init; }
    public string? RequestedHandlingName { get; init; }
    public string? ShipmentCode { get; init; }
    public Guid? ShipmentWarehouseId { get; init; }
    public string? ShipmentWarehouseCode { get; init; }
    public string? ShipmentWarehouseName { get; init; }
    public Guid? ReturnWarehouseId { get; init; }
    public string? ReturnWarehouseCode { get; init; }
    public string? ReturnWarehouseName { get; init; }
    public IReadOnlyCollection<string> CartonCodes { get; init; } = [];
    public string SettlementMethod { get; init; } = "DebtOffset";
    public string? ApprovedSettlementMethod { get; init; }
    public string? OrderPaymentMethod { get; init; }
    public decimal RequestedQuantity { get; init; }
    public decimal? ApprovedQuantity { get; init; }
    public decimal? HandledQuantity { get; init; }
    public bool RequiresCollection { get; init; }
    public bool PhysicalHandlingCompleted { get; init; }
    public bool WarehouseReceiptRequired { get; init; }
    public decimal DebtOffsetAmount { get; init; }
    public decimal RefundAmount { get; init; }
    public Guid? RefundId { get; init; }
    public string? RefundStatus { get; init; }
    public string? WarehouseReturnStatus { get; init; }
    public string? WarehouseReturnCode { get; init; }
    public Guid? WarehouseReturnId { get; init; }
    public bool ZeroCollectionWaived { get; init; }
    public decimal? WarehouseReturnReceivedQuantity { get; init; }
    public string[] ReturnRemainingQrCodes { get; init; } = [];
    public DateTimeOffset? CollectionRetryAt { get; init; }
    public int? WarehouseReturnVersion { get; init; }
    public Guid? ReplacementShipmentId { get; init; }
    public string? ReplacementStatus { get; init; }
    public int Version { get; init; }
    public IReadOnlyCollection<ReturnHandlingDocumentResult> Documents { get; init; } = [];
}
