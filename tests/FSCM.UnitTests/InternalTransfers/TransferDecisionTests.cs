using FSCM.Application.Features.InternalTransfers;
using FSCM.Domain.Entities;
using static FSCM.UnitTests.InternalTransfers.TransferFixture;
namespace FSCM.UnitTests.InternalTransfers;
[Trait("ProductionMethod", "InternalTransferService.ApproveAsync(Guid id, int expectedVersion, string operationKey, Guid userId, CancellationToken cancellationToken)")]
public sealed class TransferApproveTests
{
    private static void Decided(TransferFixture f, InternalTransferResult result, bool approved, string key, string reason = "Not needed")
    {
        var status = approved ? "Approved" : "Rejected"; Assert.Equal(TransferId, result.Id); Assert.Equal("DC-270111-01", result.TransferCode); Assert.Equal(status, result.Status); Assert.Equal(2, result.Version); Assert.Equal(SourceId, result.SourceWarehouseId); Assert.Equal(DestinationId, result.DestinationWarehouseId);
        Assert.Equal(approved ? Actor : (Guid?)null, result.ApprovedByUserId); Assert.Equal(approved ? Now : (DateTimeOffset?)null, result.ApprovedAt); Assert.Equal(approved ? null : reason, result.RejectionReason); Assert.Equal(Now, f.Row.UpdatedAt);
        Assert.All(f.Store.View!.Items, item => { Assert.Equal(status, item.Item.Status); Assert.Equal(Now, item.Item.UpdatedAt); Assert.Equal(0m, item.Item.DispatchedQuantity); Assert.Equal(0m, item.Item.ReceivedQuantity); });
        Assert.All(result.Items, item => Assert.Equal(status, item.Status)); Assert.Equal(f.Store.View.Items.Count, result.Items.Count);
        var ev = Assert.Single(f.Store.AddedEvents); Assert.Equal(TransferId, ev.WarehouseTransferId); Assert.Equal(key, ev.OperationKey); Assert.Equal(status, ev.Action); Assert.Equal("Requested", ev.FromStatus); Assert.Equal(status, ev.ToStatus); Assert.Equal(Actor, ev.PerformedByUserId); Assert.Equal(Now, ev.OccurredAt); Assert.Equal(approved ? "Phê duyệt phiếu điều chuyển" : reason, ev.Note);
        Assert.Equal(1, f.Store.Saves); Assert.Empty(f.Store.AddedTransfers); Assert.Empty(f.Store.AddedItems); f.Tokens();
    }
    private static Task<InternalTransferResult> Approve(TransferFixture f, int version = 1, string key = " approve-01 ") => f.Service.ApproveAsync(TransferId, version, key, Actor, f.Token);
    [Fact, Trait("CaseId", "TRANSFER-APPROVE-01"), Trait("Classification", "N")]
    public async Task Sufficient_stock_approves_the_request_without_reserving_it()
    {
        using var f = new TransferFixture(); f.Seed(); Decided(f, await Approve(f), true, "approve-01"); Assert.Equal(10m, f.Store.Inventory[0].Balance.AvailableQuantity); Assert.Equal(0m, f.Store.Inventory[0].Balance.ReservedQuantity);
    }

    [Fact, Trait("CaseId", "TRANSFER-APPROVE-02"), Trait("Classification", "N")]
    public async Task Every_item_is_validated_and_changed_in_a_multi_batch_transfer()
    {
        using var f = new TransferFixture(); f.Seed(); var inventory = f.Store.Inventory[1]; var item = new WarehouseTransferItem { Id = Guid.NewGuid(), WarehouseTransferId = TransferId, SourceBatchId = FarId, RequestedQuantity = 8, Status = "Requested", CreatedAt = Now.AddHours(-2), UpdatedAt = Now.AddHours(-1) }; f.Store.View = f.Store.View! with { Items = f.Store.View.Items.Append(new(item, inventory.Batch, inventory.Product, null, [])).ToArray() };
        Decided(f, await Approve(f), true, "approve-01"); Assert.Equal(2, f.Store.Calls.Count(c => c.Method == "FindInventoryForUpdateAsync")); Assert.Equal(30m, inventory.Balance.AvailableQuantity);
    }

    [Fact, Trait("CaseId", "TRANSFER-APPROVE-03"), Trait("Classification", "A")]
    public async Task Unknown_transfer_cannot_be_approved()
    {
        using var f = new TransferFixture(); f.Seed(); f.Store.View = null; await f.Error(() => Approve(f), "not_found", "Internal transfer was not found.");
    }

    [Fact, Trait("CaseId", "TRANSFER-APPROVE-04"), Trait("Classification", "A")]
    public async Task Stale_version_cannot_approve()
    {
        using var f = new TransferFixture(); f.Seed(); await f.Error(() => Approve(f, 0), "conflict", "Internal transfer was changed by another operation. Refresh and retry."); Assert.Equal("Requested", f.Row.Status);
    }

    [Fact, Trait("CaseId", "TRANSFER-APPROVE-05"), Trait("Classification", "A")]
    public async Task Already_approved_state_requires_a_matching_operation_replay()
    {
        using var f = new TransferFixture(); f.Seed(); f.Row.Status = "Approved"; f.Row.ApprovedAt = Now.AddMinutes(-30); f.Row.ApprovedByUserId = Actor; f.Item.Status = "Approved"; await f.Error(() => Approve(f), "conflict", "Internal transfer must be in Requested status.");
    }

    [Fact, Trait("CaseId", "TRANSFER-APPROVE-06"), Trait("Classification", "A")]
    public async Task Missing_source_inventory_is_reported()
    {
        using var f = new TransferFixture(); f.Seed(); f.Store.Inventory.RemoveAt(0); await f.Error(() => Approve(f), "not_found", "Source inventory was not found."); Assert.Equal("Requested", f.Item.Status);
    }

    [Fact, Trait("CaseId", "TRANSFER-APPROVE-07"), Trait("Classification", "A")]
    public async Task Insufficient_available_stock_prevents_approval()
    {
        using var f = new TransferFixture(); f.Seed(); f.Item.RequestedQuantity = 11; await f.Error(() => Approve(f), "conflict", "Source inventory is no longer sufficient for approval."); Assert.Equal("Requested", f.Item.Status);
    }

    [Fact, Trait("CaseId", "TRANSFER-APPROVE-08"), Trait("Classification", "B")]
    public async Task Stock_equal_to_requested_quantity_is_sufficient()
    {
        using var f = new TransferFixture(); f.Seed(); f.Item.RequestedQuantity = 10; Decided(f, await Approve(f), true, "approve-01"); Assert.Equal(10m, Assert.Single(f.Store.View!.Items).Item.RequestedQuantity);
    }

    [Fact, Trait("CaseId", "TRANSFER-APPROVE-09"), Trait("Classification", "B")]
    public async Task Seventy_character_operation_key_is_accepted()
    {
        using var f = new TransferFixture(); f.Seed(); var key = new string('a', 70); Decided(f, await Approve(f, key: key), true, key);
    }

    [Fact, Trait("CaseId", "TRANSFER-APPROVE-10"), Trait("Classification", "B")]
    public async Task Matching_replay_ignores_stale_version_and_does_not_revalidate_stock()
    {
        using var f = new TransferFixture(); f.Seed(); f.Row.Status = "Approved"; f.Row.Version = 2; f.Row.ApprovedByUserId = Actor; f.Row.ApprovedAt = Now.AddMinutes(-30); f.Item.Status = "Approved"; f.Event("approve-01", "Approved"); var result = await Approve(f, 0); Assert.Equal("Approved", result.Status); Assert.Equal(2, result.Version); f.NoWrites(); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "FindInventoryForUpdateAsync");
    }

}

[Trait("ProductionMethod", "InternalTransferService.RejectAsync(Guid id, int expectedVersion, string operationKey, Guid userId, string reason, CancellationToken cancellationToken)")]
public sealed class TransferRejectTests
{
    private static void Decided(TransferFixture f, InternalTransferResult result, bool approved, string key, string reason = "Not needed")
    {
        var status = approved ? "Approved" : "Rejected"; Assert.Equal(TransferId, result.Id); Assert.Equal("DC-270111-01", result.TransferCode); Assert.Equal(status, result.Status); Assert.Equal(2, result.Version); Assert.Equal(SourceId, result.SourceWarehouseId); Assert.Equal(DestinationId, result.DestinationWarehouseId);
        Assert.Equal(approved ? Actor : (Guid?)null, result.ApprovedByUserId); Assert.Equal(approved ? Now : (DateTimeOffset?)null, result.ApprovedAt); Assert.Equal(approved ? null : reason, result.RejectionReason); Assert.Equal(Now, f.Row.UpdatedAt);
        Assert.All(f.Store.View!.Items, item => { Assert.Equal(status, item.Item.Status); Assert.Equal(Now, item.Item.UpdatedAt); Assert.Equal(0m, item.Item.DispatchedQuantity); Assert.Equal(0m, item.Item.ReceivedQuantity); });
        Assert.All(result.Items, item => Assert.Equal(status, item.Status)); Assert.Equal(f.Store.View.Items.Count, result.Items.Count);
        var ev = Assert.Single(f.Store.AddedEvents); Assert.Equal(TransferId, ev.WarehouseTransferId); Assert.Equal(key, ev.OperationKey); Assert.Equal(status, ev.Action); Assert.Equal("Requested", ev.FromStatus); Assert.Equal(status, ev.ToStatus); Assert.Equal(Actor, ev.PerformedByUserId); Assert.Equal(Now, ev.OccurredAt); Assert.Equal(approved ? "Phê duyệt phiếu điều chuyển" : reason, ev.Note);
        Assert.Equal(1, f.Store.Saves); Assert.Empty(f.Store.AddedTransfers); Assert.Empty(f.Store.AddedItems); f.Tokens();
    }
    private static Task<InternalTransferResult> Reject(TransferFixture f, string reason = " Not needed ", int version = 1, string key = " reject-01 ") => f.Service.RejectAsync(TransferId, version, key, Actor, reason, f.Token);
    [Fact, Trait("CaseId", "TRANSFER-REJECT-01"), Trait("Classification", "N")]
    public async Task Rejection_records_the_trimmed_reason_and_closes_items()
    {
        using var f = new TransferFixture(); f.Seed(); Decided(f, await Reject(f), false, "reject-01");
    }

    [Fact, Trait("CaseId", "TRANSFER-REJECT-02"), Trait("Classification", "N")]
    public async Task Rejection_does_not_require_source_stock_to_still_be_available()
    {
        using var f = new TransferFixture(); f.Seed(); f.Store.Inventory.RemoveAt(0); Decided(f, await Reject(f), false, "reject-01"); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "FindInventoryForUpdateAsync");
    }

    [Fact, Trait("CaseId", "TRANSFER-REJECT-03"), Trait("Classification", "A")]
    public async Task Unknown_transfer_cannot_be_rejected()
    {
        using var f = new TransferFixture(); f.Seed(); f.Store.View = null; await f.Error(() => Reject(f), "not_found", "Internal transfer was not found.");
    }

    [Fact, Trait("CaseId", "TRANSFER-REJECT-04"), Trait("Classification", "A")]
    public async Task Stale_version_does_not_reject_the_request()
    {
        using var f = new TransferFixture(); f.Seed(); await f.Error(() => Reject(f, version: 0), "conflict", "Internal transfer was changed by another operation. Refresh and retry."); Assert.Equal("Requested", f.Row.Status);
    }

    [Fact, Trait("CaseId", "TRANSFER-REJECT-05"), Trait("Classification", "A")]
    public async Task An_approved_transfer_cannot_be_rejected_as_a_request()
    {
        using var f = new TransferFixture(); f.Seed(); f.Row.Status = "Approved"; f.Row.ApprovedByUserId = Actor; f.Row.ApprovedAt = Now.AddMinutes(-30); f.Item.Status = "Approved"; await f.Error(() => Reject(f), "conflict", "Internal transfer must be in Requested status.");
    }

    [Fact, Trait("CaseId", "TRANSFER-REJECT-06"), Trait("Classification", "A")]
    public async Task Replaying_with_a_different_rejection_reason_conflicts()
    {
        using var f = new TransferFixture(); f.Seed(); f.Row.Status = "Rejected"; f.Row.RejectionReason = "Not needed"; f.Item.Status = "Rejected"; f.Event("reject-01", "Rejected", to: "Rejected"); await f.Error(() => Reject(f, "Different reason"), "conflict", "Operation key was already used with a different rejection request.");
    }

    [Fact, Trait("CaseId", "TRANSFER-REJECT-07"), Trait("Classification", "B")]
    public async Task Whitespace_only_rejection_reason_is_rejected()
    {
        using var f = new TransferFixture(); f.Seed(); await f.Error(() => Reject(f, " "), "validation_error", "Rejection reason is required."); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "FindTransferAsync");
    }

    [Fact, Trait("CaseId", "TRANSFER-REJECT-08"), Trait("Classification", "B")]
    public async Task Seventy_character_operation_key_is_accepted()
    {
        using var f = new TransferFixture(); f.Seed(); var key = new string('r', 70); Decided(f, await Reject(f, key: key), false, key);
    }

    [Fact, Trait("CaseId", "TRANSFER-REJECT-09"), Trait("Classification", "B")]
    public async Task Seventy_one_character_operation_key_is_rejected_before_lookup()
    {
        using var f = new TransferFixture(); f.Seed(); await f.Error(() => Reject(f, key: new string('r', 71)), "validation_error", "Idempotency-Key is required and must not exceed 70 characters."); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "TRANSFER-REJECT-10"), Trait("Classification", "B")]
    public async Task Matching_normalized_rejection_replay_does_not_save_again()
    {
        using var f = new TransferFixture(); f.Seed(); f.Row.Status = "Rejected"; f.Row.Version = 2; f.Row.RejectionReason = "Not needed"; f.Item.Status = "Rejected"; f.Event("reject-01", "Rejected", to: "Rejected"); var result = await Reject(f, version: 0); Assert.Equal("Rejected", result.Status); Assert.Equal("Not needed", result.RejectionReason); Assert.Equal(2, result.Version); f.NoWrites();
    }

}
