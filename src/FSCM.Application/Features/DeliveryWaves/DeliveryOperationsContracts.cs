namespace FSCM.Application.Features.DeliveryWaves;

public sealed record DeliveryPlanTerms
{
    public DateOnly? LatestArrivalDate { get; init; }
    public decimal MinimumDeliveryCartons { get; init; }
    public int MaximumDeliveries { get; init; } = 100;
    public bool BookingRequired { get; init; }
    public bool CustomerPickup { get; init; }
    public int HoldHours { get; init; } = 24;
    public string ExpiryAction { get; init; } = "AwaitDecision";
}

public sealed record DeliveryCustomerWave(Guid? WarehouseId, DateOnly? DeliveryDate,
    IReadOnlyCollection<DeliveryDemand> Lines, DateTimeOffset? SlotStart, DateTimeOffset? SlotEnd);
public sealed record DeliveryOperationIssue(string Code, string Message, bool BlocksWithoutCorrection, Guid? WaveId = null);
public sealed record DeliveryCancellationInput(Guid ProductId, decimal Quantity);
public sealed record DeliveryDemandLineResult(Guid ProductId, string Sku, string ProductName,
    decimal OrderedQuantity, decimal ExecutionQuantity, decimal CancelledQuantity,
    decimal ProposedCancelledQuantity, decimal PlanningQuantity);
public sealed record DeliveryWarehouseOption(Guid Id, string Code, string Name);
public sealed record DeliveryRetailerPolicyResult(Guid RetailerId, int Version, DeliveryPlanTerms Terms,
    int? MaximumBackorderDays, string? AgreementReference);
public sealed record UpdateDeliveryRetailerPolicy(int ExpectedVersion, DeliveryPlanTerms Terms,
    int? MaximumBackorderDays, string? AgreementReference);

public sealed record DeliveryWaveBooking(string Status = "NotRequired", string? Reference = null,
    DateTimeOffset? SlotStart = null, DateTimeOffset? SlotEnd = null);
public sealed record ReleaseDeliveryHold(int ExpectedVersion, string? Reason);
