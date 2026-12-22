using FSCM.Application.Features.Shipments;

namespace FSCM.API.Contracts.Shipments;

public sealed record FlagShipmentExceptionRequest(string Reason, int ExpectedVersion, RecordDeliveryOutcomeData? Outcome = null);

public sealed record AssignShipmentRequest(Guid? DriverId, Guid? VehicleId, int ExpectedVersion, string? Reason = null);

public sealed record DispatchShipmentRequest(int ExpectedVersion, DateTimeOffset? ScheduledRetryAt = null, bool StartRetry = false);

public sealed record ConfirmShipmentReceiptLineRequest(
    Guid OrderLineId,
    Guid BatchId,
    decimal ReceivedQuantity,
    decimal DamagedQuantity);

public sealed record ConfirmShipmentReceiptRequest(
    IReadOnlyCollection<string>? QrCodes,
    IReadOnlyCollection<ConfirmShipmentReceiptLineRequest>? Lines,
    int ExpectedVersion,
    string? Note,
    RecordDeliveryOutcomeData? Outcome = null,
    PodInspectionData? Inspection = null);

public sealed class ConfirmPodForm
{
    public string Data { get; set; } = "";
    public List<IFormFile> Files { get; set; } = [];
}

/// <summary>F96: the warehouse confirms this delivery part physically left.</summary>
public sealed record ConfirmShipmentIssueRequest(int ExpectedVersion);
public sealed record ResolveShipmentExceptionRequest(string Reason, int ExpectedVersion);
