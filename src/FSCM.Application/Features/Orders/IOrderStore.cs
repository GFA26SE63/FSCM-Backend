using FSCM.Domain.Entities;

namespace FSCM.Application.Features.Orders;

public sealed record OrderRetailerContext(Retailer Retailer, Guid SalesGroupId, Guid? ResponsibleSalesUserId = null);

public sealed record OrderInventoryCandidate(
    Batch Batch,
    InventoryBalance Balance,
    Warehouse Warehouse,
    decimal? WarehouseLatitude,
    decimal? WarehouseLongitude,
    decimal ActiveLockedQuantity = 0m,
    bool ProductionRecallHeld = false);

public sealed record OrderMlorSnapshot(
    string SourceScope,
    Guid? SourceRuleId,
    int SourceVersion,
    Guid? ProductCategoryId,
    decimal MinimumLifeRatio,
    int? MinimumLifeHours,
    DateTimeOffset ResolvedAt);

public sealed record OrderLineView(
    SalesOrderLine Line,
    IReadOnlyCollection<Allocation> Allocations,
    OrderPromotion? OrdinaryPromotion);

/// <summary>One warehouse shipment part (F92), as read for the order detail/timeline views.</summary>
public sealed record OrderShipmentView(
    Guid Id,
    string Status,
    DateTimeOffset? DispatchedAt,
    DateTimeOffset? ReceivedAt);

public sealed record OrderView(
    SalesOrder Order,
    IReadOnlyCollection<OrderLineView> Lines,
    IReadOnlyCollection<OrderStatusHistory> History,
    IReadOnlyCollection<OrderShipmentView> Shipments,
    IReadOnlyDictionary<Guid, string> BatchCodes,
    IReadOnlyDictionary<Guid, string> WarehouseCodes,
    IReadOnlyDictionary<Guid, int> InventoryVersions)
{
    public string? FulfillmentStatus { get; init; }
    public string? PaymentStatus { get; init; }
    public decimal? DeliveryAmount { get; init; }
    public OrderAllocationReadContext? AllocationContext { get; init; }

    /// <summary>The order's payment ledger (F64), when one exists.</summary>
    public Payment? Payment { get; init; }
    public decimal AllocationRecoveryPriceReduction { get; init; }
    public bool CancelledByAllocationRecovery { get; init; }
}

public sealed record OrderAllocationReadContext(
    Guid RunId,
    string RunCode,
    string RunStatus,
    string OrderResult,
    string? ShortageReason,
    Guid PlanVersionId,
    int PlanVersionNumber,
    string PlanStatus,
    DateTimeOffset PricedAt,
    IReadOnlyCollection<OrderAllocationFragmentView> Fragments,
    IReadOnlyCollection<OrderWarehouseProgressView> WarehouseProgress)
{
    public FSCM.Application.Features.AllocationRuns.AllocationAudit? Audit { get; init; }
}

public sealed record OrderAllocationFragmentView(
    Guid AllocationId,
    Guid PlanPriceId,
    Guid SalesOrderLineId,
    Guid BatchId,
    string BatchCode,
    DateOnly BatchExpirationDate,
    Guid WarehouseId,
    string WarehouseCode,
    decimal Quantity,
    int Sequence,
    decimal WeightedScore,
    decimal? DistanceMeters,
    DateTimeOffset EstimatedArrivalAt,
    decimal RemainingLifeHoursAtArrival,
    decimal ListUnitPrice,
    decimal BaseUnitPrice,
    decimal RemainingShelfLifePercent,
    Guid? DiscountRuleId,
    string? DiscountRuleScope,
    string? DiscountRuleCode,
    int DiscountRuleVersion,
    string? DiscountType,
    decimal? DiscountValue,
    decimal ShelfLifeDiscountPerUnit,
    decimal FinalUnitPrice,
    decimal NetAmount,
    string DiscountReason);

public sealed record OrderWarehouseProgressView(
    Guid WarehouseId,
    string WarehouseCode,
    Guid? PickingListId,
    string? PickingCode,
    string? PickingStatus,
    Guid? ShipmentId,
    string? ShipmentCode,
    string? ShipmentStatus,
    decimal PlannedQuantity,
    decimal PickedQuantity,
    decimal ReceivedQuantity);

public interface IOrderStore
{
    Task<bool> DemandHasExecutionAsync(Guid orderId, CancellationToken ct) => Task.FromResult(false);
    Task<OrderLineView[]?> AcceptedBillingLinesAsync(Guid rootId, CancellationToken ct) =>
        Task.FromResult<OrderLineView[]?>(null);
    Task<IReadOnlyCollection<LoyaltyProgram>> ListEligibleLoyaltyProgramsAsync(Guid retailerId, DateTimeOffset at, CancellationToken cancellationToken);
    Task<SalesOrder?> FindByClientOrderKeyAsync(Guid clientOrderKey, CancellationToken cancellationToken);
    Task<OrderRetailerContext?> FindLinkedRetailerContextAsync(Guid userId, Guid retailerId, CancellationToken cancellationToken) =>
        Task.FromResult<OrderRetailerContext?>(null);
    Task<OrderRetailerContext?> FindAnyRetailerContextAsync(Guid retailerId, CancellationToken cancellationToken) =>
        Task.FromResult<OrderRetailerContext?>(null);
    Task<OrderRetailerContext?> FindRetailerContextAsync(Guid salesUserId, Guid retailerId, CancellationToken cancellationToken);
    Task<Product?> FindPublishedProductAsync(Guid productId, CancellationToken cancellationToken);
    Task<IReadOnlyCollection<OrderInventoryCandidate>> ListCandidatesAsync(Guid productId, CancellationToken cancellationToken);
    Task<MapLocation?> FindRetailerLocationAsync(Guid retailerId, CancellationToken cancellationToken);
    Task<OrderMlorSnapshot?> ResolveMlorAsync(
        Guid retailerId, Guid productId, DateTimeOffset at, CancellationToken cancellationToken);
    Task<string?> FindConfigurationAsync(string key, CancellationToken cancellationToken);
    Task<string> NextOrderCodeAsync(CancellationToken cancellationToken);
    Task<OrderView?> FindAsync(Guid orderId, bool forUpdate, CancellationToken cancellationToken);
    Task<OrderView?> FindByCodeAsync(string orderCode, bool forUpdate, CancellationToken cancellationToken);
    Task<(IReadOnlyCollection<OrderView> Items, int TotalCount)> ListAsync(
        Guid actorUserId, string actorRole, OrderListQuery query, CancellationToken cancellationToken);
    Task<bool> CanViewAsync(OrderView order, Guid actorUserId, string actorRole, CancellationToken cancellationToken);
    void AddOrder(SalesOrder order);
    void AddLine(SalesOrderLine line);
    void AddAllocation(Allocation allocation);
    void AddPromotion(OrderPromotion promotion);
    void AddHistory(OrderStatusHistory history);
    void AddAuditLog(AuditLog auditLog);
    Task SaveChangesAsync(CancellationToken cancellationToken);
    Task ExecuteInTransactionAsync(
        Func<CancellationToken, Task> operation,
        CancellationToken cancellationToken);
    void ClearTracking();
    Task LockOrderAsync(Guid orderId, CancellationToken ct) => Task.CompletedTask;
    Task<AuditLog?> FindShortageRevisionAsync(Guid orderId, Guid revisionKey, CancellationToken ct) =>
        Task.FromResult<AuditLog?>(null);
    Task ReplaceUnallocatedLinesAsync(Guid orderId, CancellationToken ct) =>
        throw new NotSupportedException("Shortage revision is not supported by this store.");
}

