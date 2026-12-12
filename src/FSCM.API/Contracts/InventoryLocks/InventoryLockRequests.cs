namespace FSCM.API.Contracts.InventoryLocks;

/// <summary>
/// Locks a damaged/expired quantity of a batch out of the issuable pool (F100).
/// <c>Reason</c> accepts a built-in code (Expired, Damaged, QualityHold, Recall, Other) or an enabled custom code (Custom-xxxx) from inventory.lock_reasons.
/// </summary>
public sealed record CreateInventoryLockRequest(
    Guid BatchId, decimal Quantity, string Reason, string? Note = null, string? CartonCode = null, string? PalletCode = null,
    bool WholeBatch = false);

public sealed record ReleaseInventoryLockRequest(int ExpectedVersion, string? Note = null);
