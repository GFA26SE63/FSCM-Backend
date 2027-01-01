using FSCM.Application.Features.QrLabels;
using FSCM.Domain.Entities;
using static FSCM.UnitTests.QrLabels.QrFixture;
namespace FSCM.UnitTests.QrLabels;

[Trait("ProductionMethod", "QrLabelService.SplitAsync(string qrCode, SplitQrLabelData data, string operationKey, Guid userId, string role, CancellationToken cancellationToken)")]
public sealed class QrSplitTests
{
    private static void Split(QrFixture f, QrLabelResult result, decimal taken = 1, decimal remaining = 3)
    {
        Assert.Equal(2, f.Store.AddedLabels.Count); var child = f.Store.AddedLabels[0]; var replacement = f.Store.AddedLabels[1]; Assert.NotEqual(child.Id, replacement.Id); Assert.NotEqual(Guid.Empty, child.Id); Assert.NotEqual(Guid.Empty, replacement.Id);
        Assert.Equal("Split", f.Row.Status); Assert.Equal(4m, f.Row.Quantity); Assert.Equal(3, f.Row.Version); Assert.Equal(Now, f.Row.InvalidatedAt); Assert.Equal(Now, f.Row.UpdatedAt);
        Assert.Equal(taken, child.Quantity); Assert.Equal(remaining, replacement.Quantity); Assert.Equal("TEM-001001", child.QrCode); Assert.Equal("TEM-001002", replacement.QrCode);
        Assert.All(f.Store.AddedLabels, row => { Assert.Equal(BatchId, row.BatchId); Assert.Equal(WarehouseId, row.CurrentWarehouseId); Assert.Equal(ReceiptId, row.GoodsReceiptId); Assert.Equal(Id, row.ParentLabelId); Assert.Equal(Id, row.RootLabelId); Assert.Equal("Available", row.Status); Assert.Equal(1, row.Version); Assert.Equal(Now, row.GeneratedAt); Assert.Equal(Now, row.UpdatedAt); Assert.Null(row.BlobUrl); Assert.Null(row.InvalidatedAt); });
        Assert.Equal(child.Id, result.Id); Assert.Equal("TEM-001001", result.QrCode); Assert.Equal(taken, result.Quantity); Assert.Equal("Available", result.Status); Assert.Equal(Id, result.ParentLabelId); Assert.Equal("TEM-001000", result.ParentQrCode); Assert.Equal(Id, result.RootLabelId); Assert.Equal("TEM-001000", result.RootQrCode); Assert.Equal(ReceiptId, result.GoodsReceiptId); Assert.Equal("RCPT01", result.ReceiptCode); Assert.Null(result.BlobUrl); Assert.Equal(1, result.Version);
        Assert.Equal(3, f.Store.AddedEvents.Count); Assert.Equal(new[] { "split-01 :source", "split-01 :replacement", "split-01" }, f.Store.AddedEvents.Select(e => e.OperationKey)); Assert.Equal(new[] { Id, replacement.Id, child.Id }, f.Store.AddedEvents.Select(e => e.BatchQrLabelId)); Assert.Equal(new[] { 4m, remaining, taken }, f.Store.AddedEvents.Select(e => e.Quantity)); Assert.Equal(new[] { "Split", "Available", "Available" }, f.Store.AddedEvents.Select(e => e.ToStatus));
        Assert.All(f.Store.AddedEvents, ev => { Assert.Equal("Split", ev.EventType); Assert.Equal(Actor, ev.PerformedByUserId); Assert.Equal(WarehouseId, ev.WarehouseId); Assert.Equal(Now, ev.OccurredAt); });
        Assert.Equal("TEM-001001", f.Store.AddedEvents[0].ReferenceCode); Assert.Equal("TEM-001000", f.Store.AddedEvents[1].ReferenceCode); Assert.Equal("TEM-001000", f.Store.AddedEvents[2].ReferenceCode);
        Assert.Equal(1, f.Store.Saves); Assert.Equal(10m, f.Store.Batch!.Quantity); Assert.Equal(10m, f.Store.Balance!.PhysicalQuantity); f.Tokens();
    }
    [Fact, Trait("CaseId", "QR-SPLIT-SERVICE-01"), Trait("Classification", "N")]
    public async Task Split_retires_the_parent_and_creates_taken_and_replacement_labels()
    {
        using var f = new QrFixture(); Split(f, await f.Split());
    }

    [Fact, Trait("CaseId", "QR-SPLIT-SERVICE-02"), Trait("Classification", "N")]
    public async Task Matching_split_replay_returns_the_existing_child_without_new_codes()
    {
        using var f = new QrFixture(); f.Row.Status = "Split"; f.Row.Version = 3; f.Row.InvalidatedAt = Now.AddMinutes(-30);
        var child = new BatchQrLabel { Id = Guid.Parse("ba000000-0000-0000-0000-000000000040"), BatchId = BatchId, CurrentWarehouseId = WarehouseId, GoodsReceiptId = ReceiptId, ParentLabelId = Id, RootLabelId = Id, QrCode = "TEM-001001", Quantity = 1, Status = "Available", Version = 1, GeneratedAt = Now.AddMinutes(-30), UpdatedAt = Now.AddMinutes(-30) };
        var replacement = new BatchQrLabel { Id = Guid.Parse("ba000000-0000-0000-0000-000000000041"), BatchId = BatchId, CurrentWarehouseId = WarehouseId, GoodsReceiptId = ReceiptId, ParentLabelId = Id, RootLabelId = Id, QrCode = "TEM-001002", Quantity = 3, Status = "Available", Version = 1, GeneratedAt = Now.AddMinutes(-30), UpdatedAt = Now.AddMinutes(-30) }; f.Store.Labels.AddRange([child, replacement]);
        f.Store.Events.Add(new() { Id = Guid.NewGuid(), BatchQrLabelId = child.Id, WarehouseId = WarehouseId, PerformedByUserId = Actor, OperationKey = "split-01", EventType = "Split", ReferenceCode = "TEM-001000", Quantity = 1, FromStatus = "Available", ToStatus = "Available", OccurredAt = Now.AddMinutes(-30) });
        var result = await f.Split(); Assert.Equal(child.Id, result.Id); Assert.Equal(1m, result.Quantity); Assert.Equal(Id, result.ParentLabelId); Assert.Equal(Id, result.RootLabelId); Assert.Equal("Split", f.Row.Status); f.NoWrites(); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "NextQrCodeAsync");
    }

    [Fact, Trait("CaseId", "QR-SPLIT-SERVICE-03"), Trait("Classification", "A")]
    public async Task Unknown_parent_label_is_reported()
    {
        using var f = new QrFixture(); f.Store.Labels.Clear(); await f.Error(() => f.Split(), "not_found", "QR label was not found.");
    }

    [Fact, Trait("CaseId", "QR-SPLIT-SERVICE-04"), Trait("Classification", "A")]
    public async Task Keeper_without_warehouse_scope_cannot_split()
    {
        using var f = new QrFixture(); f.Store.Accessible = false; await f.Error(() => f.Split(), "forbidden", "You are not assigned to this warehouse.");
    }

    [Fact, Trait("CaseId", "QR-SPLIT-SERVICE-05"), Trait("Classification", "A")]
    public async Task Picked_parent_is_not_available_for_splitting()
    {
        using var f = new QrFixture(); f.Row.Status = "Picked"; await f.Error(() => f.Split(), "conflict", "Only an available label can be split."); Assert.Equal(4m, f.Row.Quantity);
    }

    [Fact, Trait("CaseId", "QR-SPLIT-SERVICE-06"), Trait("Classification", "A")]
    public async Task Stale_version_prevents_parent_retirement()
    {
        using var f = new QrFixture(); await f.Error(() => f.Split(version: 1), "conflict", "QR label was changed by another operation. Refresh and retry."); Assert.Equal("Available", f.Row.Status); Assert.Null(f.Row.InvalidatedAt);
    }

    [Fact, Trait("CaseId", "QR-SPLIT-SERVICE-07"), Trait("Classification", "A")]
    public async Task Operation_key_cannot_be_reused_from_another_action()
    {
        using var f = new QrFixture(); f.Existing("split-01", "Inspected"); await f.Error(() => f.Split(), "conflict", "Operation key was already used for a different QR label action.");
    }

    [Fact, Trait("CaseId", "QR-SPLIT-SERVICE-08"), Trait("Classification", "B")]
    public async Task Zero_split_quantity_is_rejected()
    {
        using var f = new QrFixture(); await f.Error(() => f.Split(0), "validation_error", "Split quantity must be a positive whole number of cartons.");
    }

    [Fact, Trait("CaseId", "QR-SPLIT-SERVICE-09"), Trait("Classification", "B")]
    public async Task Split_equal_to_parent_quantity_is_rejected()
    {
        using var f = new QrFixture(); await f.Error(() => f.Split(4), "validation_error", "Split quantity must be less than the parent label quantity."); Assert.Equal("Available", f.Row.Status);
    }

    [Fact, Trait("CaseId", "QR-SPLIT-SERVICE-10"), Trait("Classification", "B")]
    public async Task Largest_whole_split_below_parent_quantity_leaves_one_carton()
    {
        using var f = new QrFixture(); Split(f, await f.Split(3), 3, 1);
    }

}

[Trait("ProductionMethod", "QrLabelSplit.Create(BatchQrLabel source, decimal takenQuantity, string takenCode, string replacementCode, string takenStatus, DateTimeOffset now, string sourceStatus = \"Available\")")]
public sealed class QrLabelSplitRuleTests
{
    private static (BatchQrLabel Taken, BatchQrLabel Replacement) Create(QrFixture f, decimal quantity = 2)
        => QrLabelSplit.Create(f.Row, quantity, "TAKEN01", "REPLACE01", "Picked", Now);
    private static void Children(QrFixture f, (BatchQrLabel Taken, BatchQrLabel Replacement) result, decimal taken = 2, decimal remaining = 2, Guid? root = null)
    {
        Assert.NotEqual(result.Taken.Id, result.Replacement.Id); Assert.NotEqual(Guid.Empty, result.Taken.Id); Assert.NotEqual(Guid.Empty, result.Replacement.Id);
        Assert.Equal("TAKEN01", result.Taken.QrCode); Assert.Equal("REPLACE01", result.Replacement.QrCode); Assert.Equal(taken, result.Taken.Quantity); Assert.Equal(remaining, result.Replacement.Quantity); Assert.Equal("Picked", result.Taken.Status); Assert.Equal("Available", result.Replacement.Status);
        foreach (var child in new[] { result.Taken, result.Replacement }) { Assert.Equal(Id, child.ParentLabelId); Assert.Equal(root ?? Id, child.RootLabelId); Assert.Equal(BatchId, child.BatchId); Assert.Equal(WarehouseId, child.CurrentWarehouseId); Assert.Equal(ReceiptId, child.GoodsReceiptId); Assert.Equal(1, child.Version); Assert.Equal(Now, child.GeneratedAt); Assert.Equal(Now, child.UpdatedAt); Assert.Null(child.CurrentPalletId); Assert.Null(child.BlobUrl); }
        Assert.Equal(4m, f.Row.Quantity); Assert.Equal("Split", f.Row.Status); Assert.Equal(3, f.Row.Version); Assert.Equal(Now, f.Row.InvalidatedAt); Assert.Equal(Now, f.Row.UpdatedAt); f.NoWrites();
    }
    private static void Error(QrFixture f, decimal quantity, string code, string message)
    { var error = Assert.Throws<QrLabelOperationException>(() => Create(f, quantity)); Assert.Equal(code, error.Code); Assert.Equal(message, error.Message); Assert.Equal(2, f.Row.Version); Assert.Null(f.Row.InvalidatedAt); Assert.Equal(4m, f.Row.Quantity); f.NoWrites(); }
    [Fact, Trait("CaseId", "QR-SPLIT-RULE-01"), Trait("Classification", "N")]
    public void Own_root_identity_and_receipt_are_copied_to_both_children()
    {
        using var f = new QrFixture(); Children(f, Create(f));
    }

    [Fact, Trait("CaseId", "QR-SPLIT-RULE-02"), Trait("Classification", "N")]
    public void Ancestor_root_identity_is_preserved_instead_of_replaced_by_parent()
    {
        using var f = new QrFixture(); var root = Guid.Parse("ba000000-0000-0000-0000-000000000050"); f.Row.RootLabelId = root; f.Row.ParentLabelId = root; Children(f, Create(f), root: root);
    }

    [Fact, Trait("CaseId", "QR-SPLIT-RULE-03"), Trait("Classification", "N")]
    public void Legacy_label_without_root_uses_its_own_id_as_the_child_root()
    {
        using var f = new QrFixture(); f.Row.RootLabelId = null; Children(f, Create(f));
    }

    [Fact, Trait("CaseId", "QR-SPLIT-RULE-04"), Trait("Classification", "A")]
    public void Unavailable_source_is_rejected_before_mutation()
    {
        using var f = new QrFixture(); f.Row.Status = "InTransit"; Error(f, 2, "conflict", "Only an available source label can be split."); Assert.Equal("InTransit", f.Row.Status);
    }

    [Fact, Trait("CaseId", "QR-SPLIT-RULE-05"), Trait("Classification", "A")]
    public void Fractional_split_quantity_is_rejected()
    {
        using var f = new QrFixture(); Error(f, 1.5m, "validation_error", "Split quantity must be a positive whole number below the source quantity.");
    }

    [Fact, Trait("CaseId", "QR-SPLIT-RULE-06"), Trait("Classification", "B")]
    public void Zero_split_quantity_is_rejected()
    {
        using var f = new QrFixture(); Error(f, 0, "validation_error", "Split quantity must be a positive whole number below the source quantity.");
    }

    [Fact, Trait("CaseId", "QR-SPLIT-RULE-07"), Trait("Classification", "B")]
    public void One_carton_is_the_smallest_accepted_whole_split()
    {
        using var f = new QrFixture(); Children(f, Create(f, 1), 1, 3);
    }

    [Fact, Trait("CaseId", "QR-SPLIT-RULE-08"), Trait("Classification", "B")]
    public void Three_cartons_is_the_largest_accepted_split_of_four()
    {
        using var f = new QrFixture(); Children(f, Create(f, 3), 3, 1);
    }

    [Fact, Trait("CaseId", "QR-SPLIT-RULE-09"), Trait("Classification", "B")]
    public void Quantity_equal_to_source_is_rejected()
    {
        using var f = new QrFixture(); Error(f, 4, "validation_error", "Split quantity must be a positive whole number below the source quantity.");
    }

    [Fact, Trait("CaseId", "QR-SPLIT-RULE-10"), Trait("Classification", "B")]
    public void Quantity_one_above_source_is_rejected()
    {
        using var f = new QrFixture(); Error(f, 5, "validation_error", "Split quantity must be a positive whole number below the source quantity.");
    }

}
