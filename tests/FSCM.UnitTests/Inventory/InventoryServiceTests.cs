using FSCM.Application.Features.Inventory;
using FSCM.Domain.Entities;
using static FSCM.UnitTests.Inventory.ReceiptFixture;

namespace FSCM.UnitTests.Inventory;

[Trait("ProductionMethod", "InventoryService.CreateReceiptAsync(Guid actorUserId, string actorRole, Guid warehouseId, string idempotencyKey, IReadOnlyCollection<ReceiveGoodsLineData> lines, CancellationToken cancellationToken)")]
public sealed class InventoryReceiptCreateTests
{
    [Fact, Trait("CaseId", "RECEIPT-CREATE-01"), Trait("Classification", "N")]
    public async Task Pending_receipt_normalizes_key_and_lot_and_does_not_change_stock()
    {
        using var f = new ReceiptFixture(); var input = Line() with { SourceLotCode = "  lot-a  " };
        var result = await f.Create([input]); f.Created(result, [Line() with { SourceLotCode = "LOT-A" }], RequestHash);
        Assert.Null(Assert.Single(result.Lines).BatchId);
        Assert.Equal((Actor, Role, WarehouseId), Assert.IsType<(Guid, string, Guid)>(f.Store.Calls[0].Argument));
    }

    [Fact, Trait("CaseId", "RECEIPT-CREATE-02"), Trait("Classification", "N")]
    public async Task Matching_idempotency_key_returns_the_saved_receipt_without_new_rows_or_codes()
    {
        using var f = new ReceiptFixture(); var receipt = f.Seed(); var result = await f.Create();
        f.Projected(result, receipt); f.NoWrites(); Assert.Equal(2, f.Store.Calls.Count);
        Assert.Equal(Key, f.Store.Calls[1].Argument); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "NextReceiptCodeAsync");
    }

    [Fact, Trait("CaseId", "RECEIPT-CREATE-03"), Trait("Classification", "A")]
    public async Task Changed_payload_cannot_reuse_an_existing_idempotency_key()
    {
        using var f = new ReceiptFixture(); var receipt = f.Seed();
        await f.Error(() => f.Create([Line() with { Quantity = 4m }]), "conflict", "Idempotency key was already used for a different goods receipt.");
        Assert.Equal(RequestHash, receipt.RequestHash); Assert.Equal(3m, Assert.Single(f.Store.Lines).ReceivedQuantity);
    }

    [Fact, Trait("CaseId", "RECEIPT-CREATE-04"), Trait("Classification", "A")]
    public async Task Replay_rechecks_current_warehouse_access_before_reading_the_saved_receipt()
    {
        using var f = new ReceiptFixture(); f.Seed(); f.Store.CanAccess = false;
        await f.Error(() => f.Create(), "forbidden", "User cannot create a goods receipt for this warehouse.");
        Assert.Equal("CanAccessWarehouseAsync", Assert.Single(f.Store.Calls).Method);
    }

    [Fact, Trait("CaseId", "RECEIPT-CREATE-05"), Trait("Classification", "B")]
    public async Task Fractional_cartons_are_rejected_before_creating_header_or_lines()
    {
        using var f = new ReceiptFixture(); await f.Error(() => f.Create([Line() with { Quantity = 0.5m }]), "validation_error", "Received quantity must be a positive whole number of cartons.");
        Assert.DoesNotContain(f.Store.Calls, c => c.Method == "NextReceiptCodeAsync");
    }

    [Fact, Trait("CaseId", "RECEIPT-CREATE-06"), Trait("Classification", "B")]
    public async Task Goods_expiring_on_the_current_Vietnam_date_cannot_be_received()
    {
        using var f = new ReceiptFixture(); await f.Error(() => f.Create([Line() with { ExpirationDate = Today }]), "validation_error", "Expired goods or goods expiring today cannot be received.");
        Assert.DoesNotContain(f.Store.Calls, c => c.Method == "FindProductAsync");
    }

    [Fact, Trait("CaseId", "RECEIPT-CREATE-07"), Trait("Classification", "B")]
    public async Task Production_on_the_next_Vietnam_day_is_rejected()
    {
        using var f = new ReceiptFixture(); await f.Error(() => f.Create([Line() with { ProductionDate = Today.AddDays(1) }]), "validation_error", "Production date cannot be in the future.");
        Assert.DoesNotContain(f.Store.Calls, c => c.Method == "FindProductAsync");
    }

    [Fact, Trait("CaseId", "RECEIPT-CREATE-08"), Trait("Classification", "B")]
    public async Task Equal_production_and_expiry_dates_hit_the_chronology_guard_first()
    {
        using var f = new ReceiptFixture(); await f.Error(() => f.Create([Line() with { ProductionDate = Today, ExpirationDate = Today }]),
            "validation_error", "Production date must be before expiration date."); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "FindProductAsync");
    }

    [Fact, Trait("CaseId", "RECEIPT-CREATE-09"), Trait("Classification", "B")]
    public async Task One_hundred_distinct_lot_lines_are_accepted_with_one_header_and_save()
    {
        using var f = new ReceiptFixture(); var lines = Enumerable.Range(1, 100).Select(i => Line() with { SourceLotCode = $"LOT-{i:D3}", Quantity = 1m }).ToArray();
        var result = await f.Create(lines); f.Created(result, lines); Assert.Equal(100, result.Lines.Count);
        Assert.Equal(100, f.Store.Calls.Count(c => c.Method == "FindProductAsync"));
    }

    [Fact, Trait("CaseId", "RECEIPT-CREATE-10"), Trait("Classification", "B")]
    public async Task The_hundred_and_first_line_is_rejected_before_warehouse_access()
    {
        using var f = new ReceiptFixture(); var lines = Enumerable.Range(1, 101).Select(i => Line() with { SourceLotCode = $"LOT-{i:D3}" }).ToArray();
        await f.Error(() => f.Create(lines), "validation_error", "A goods receipt must contain between 1 and 100 lines."); Assert.Empty(f.Store.Calls);
    }

}

[Trait("ProductionMethod", "InventoryService.ApproveReceiptAsync(Guid receiptId, Guid actorUserId, string actorRole, CancellationToken cancellationToken, bool documentWorkflow = false)")]
public sealed class InventoryReceiptApproveTests
{
    [Fact, Trait("CaseId", "RECEIPT-APPROVE-01"), Trait("Classification", "N")]
    public async Task Document_workflow_flag_bypasses_the_legacy_gate_and_approval_writes_stock_ledger_and_QR()
    {
        using var f = new ReceiptFixture(); var receipt = f.Seed(); f.Store.DocumentControlled = true;
        var result = await f.Approve(workflow: true); f.Approved(result, receipt);
        Assert.DoesNotContain(f.Store.Calls, c => c.Method == "IsDocumentControlledReceiptAsync");
        Assert.Contains(f.Store.Calls, c => c.Method == "CanAccessWarehouseAsync" && Equals(c.Argument, (Actor, Role, WarehouseId)));
        var batch = Assert.Single(f.Store.AddedBatches); Assert.NotEqual(Guid.Empty, batch.Id); Assert.Equal(batch.Id, batch.RootBatchId);
        Assert.Equal("WH-01-SKU-01-01012027-21012027", batch.BatchCode); Assert.Equal(WarehouseId, batch.WarehouseId); Assert.Equal(ProductId, batch.ProductId);
        Assert.Equal(new DateOnly(2027, 1, 1), batch.ProductionDate); Assert.Equal(new DateOnly(2027, 1, 21), batch.ExpirationDate);
        Assert.Equal(3m, batch.Quantity); Assert.Equal("InStock", batch.StockStatus); Assert.Equal("Valid", batch.ExpiryStatus);
        Assert.Equal(1, batch.Version); Assert.Equal(Now, batch.CreatedAt); Assert.Equal(Now, batch.UpdatedAt);
        var line = Assert.Single(f.Store.Lines); Assert.Equal(line.Id, batch.GoodsReceiptLineId);
        var balance = Assert.Single(f.Store.AddedBalances); Assert.NotEqual(Guid.Empty, balance.Id); Assert.Equal(batch.Id, balance.BatchId);
        Assert.Equal((3m, 0m, 3m, 1), (balance.PhysicalQuantity, balance.ReservedQuantity, balance.AvailableQuantity, balance.Version)); Assert.Equal(Now, balance.UpdatedAt);
        f.Ledger(Assert.Single(f.Store.Transactions), batch.Id, line.Id, 3m, 3m, 0m, 3m); f.Label(batch.Id, 3m);
        Assert.Equal(batch.Id, Assert.Single(result.Lines).BatchId);
    }

    [Fact, Trait("CaseId", "RECEIPT-APPROVE-02"), Trait("Classification", "N")]
    public async Task Existing_batch_merge_preserves_reserved_stock_and_original_receipt_line_identity()
    {
        using var f = new ReceiptFixture(); var receipt = f.Seed(); var stock = f.SeedStock(); var originalLine = stock.Batch.GoodsReceiptLineId;
        var result = await f.Approve(); f.Approved(result, receipt); Assert.Empty(f.Store.AddedBatches); Assert.Empty(f.Store.AddedBalances);
        Assert.Equal(13m, stock.Batch.Quantity); Assert.Equal(5, stock.Batch.Version); Assert.Equal(originalLine, stock.Batch.GoodsReceiptLineId);
        Assert.Equal(Now, stock.Batch.UpdatedAt); Assert.Equal(Now.AddDays(-1), stock.Batch.CreatedAt);
        Assert.Equal((13m, 4m, 9m, 8), (stock.Balance.PhysicalQuantity, stock.Balance.ReservedQuantity, stock.Balance.AvailableQuantity, stock.Balance.Version)); Assert.Equal(Now, stock.Balance.UpdatedAt);
        f.Ledger(Assert.Single(f.Store.Transactions), stock.Batch.Id, Assert.Single(f.Store.Lines).Id, 3m, 13m, 4m, 9m); f.Label(stock.Batch.Id, 3m);
        Assert.Equal(stock.Batch.Id, Assert.Single(f.Store.Calls.Where(c => c.Method == "FindBalanceForUpdateAsync")).Argument);
    }

    [Fact, Trait("CaseId", "RECEIPT-APPROVE-03"), Trait("Classification", "N")]
    public async Task Same_batch_identity_is_reused_within_one_receipt_and_only_received_quantity_is_labelled()
    {
        using var f = new ReceiptFixture(); var receipt = f.Seed("Pending", Line(), Line() with { SourceLotCode = "lot-b", Quantity = 2m });
        var result = await f.Approve(); f.Approved(result, receipt); var batch = Assert.Single(f.Store.AddedBatches); var balance = Assert.Single(f.Store.AddedBalances);
        Assert.Equal(5m, batch.Quantity); Assert.Equal(2, batch.Version); Assert.Equal((5m, 0m, 5m, 2), (balance.PhysicalQuantity, balance.ReservedQuantity, balance.AvailableQuantity, balance.Version));
        Assert.Single(f.Store.Calls.Where(c => c.Method == "FindBatchForUpdateAsync")); Assert.Equal(2, f.Store.Transactions.Count);
        f.Ledger(f.Store.Transactions[0], batch.Id, f.Store.Lines[0].Id, 3m, 3m, 0m, 3m); f.Ledger(f.Store.Transactions[1], batch.Id, f.Store.Lines[1].Id, 2m, 5m, 0m, 5m);
        f.Label(batch.Id, 5m); Assert.All(result.Lines, l => Assert.Equal(batch.Id, l.BatchId));
    }

    [Fact, Trait("CaseId", "RECEIPT-APPROVE-04"), Trait("Classification", "N")]
    public async Task Different_production_dates_create_separate_batches_while_current_read_join_returns_four_rows()
    {
        using var f = new ReceiptFixture(); var receipt = f.Seed("Pending", Line(), Line() with { ProductionDate = new(2027, 1, 2), SourceLotCode = "lot-b" });
        var result = await f.Approve(); f.Approved(result, receipt, readRows: 4);
        Assert.Equal(2, f.Store.AddedBatches.Count); Assert.Equal(2, f.Store.AddedBalances.Count); Assert.Equal(2, f.Store.Transactions.Count);
        Assert.Equal(new[] { "WH-01-SKU-01-01012027-21012027", "WH-01-SKU-01-02012027-21012027" }, f.Store.AddedBatches.Select(b => b.BatchCode));
        Assert.Equal(2, f.Store.AddedBatches.Select(b => b.Id).Distinct().Count()); Assert.All(f.Store.AddedBatches, b => { Assert.Equal(3m, b.Quantity); Assert.Equal(1, b.Version); });
        Assert.All(f.Store.AddedBalances, b => Assert.Equal((3m, 0m, 3m), (b.PhysicalQuantity, b.ReservedQuantity, b.AvailableQuantity)));
        Assert.Equal(2, f.Store.Labels.Count); Assert.All(f.Store.Labels, l => Assert.Equal(3m, l.Quantity)); Assert.Equal(2, f.Store.Events.Count);
        Assert.All(f.Store.Lines, line => Assert.Equal(2, result.Lines.Count(row => row.Id == line.Id)));
        Assert.Equal(2, f.Store.Calls.Count(c => c.Method == "FindBatchForUpdateAsync"));
    }

    [Fact, Trait("CaseId", "RECEIPT-APPROVE-05"), Trait("Classification", "N")]
    public async Task Already_received_receipt_returns_without_reapplying_stock_or_labels()
    {
        using var f = new ReceiptFixture(); var receipt = f.Seed("Received"); var stock = f.SeedStock();
        var result = await f.Approve(); f.Projected(result, receipt); f.NoWrites();
        Assert.Equal(10m, stock.Batch.Quantity); Assert.Equal(10m, stock.Balance.PhysicalQuantity); Assert.Equal(4, stock.Batch.Version); Assert.Equal(7, stock.Balance.Version);
        Assert.Equal(Now.AddMinutes(-1), receipt.ApprovedAt); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "FindBatchForUpdateAsync");
    }

    [Fact, Trait("CaseId", "RECEIPT-APPROVE-06"), Trait("Classification", "A")]
    public async Task Document_controlled_receipt_cannot_be_approved_through_the_legacy_entry_path()
    {
        using var f = new ReceiptFixture(); var receipt = f.Seed(); f.Store.DocumentControlled = true;
        await f.Error(() => f.Approve(), "conflict", "Quét và xác nhận trên phiếu nhập kho trước khi ghi nhận tồn.");
        Assert.Equal("IsDocumentControlledReceiptAsync", Assert.Single(f.Store.Calls).Method); Assert.Equal("Pending", receipt.Status);
    }

    [Fact, Trait("CaseId", "RECEIPT-APPROVE-07"), Trait("Classification", "A")]
    public async Task Warehouse_access_denial_prevents_any_stock_or_receipt_mutation()
    {
        using var f = new ReceiptFixture(); var receipt = f.Seed(); f.Store.CanAccess = false;
        await f.Error(() => f.Approve(), "forbidden", "User cannot approve this goods receipt."); Assert.Equal("Pending", receipt.Status); Assert.Equal(0, receipt.Version);
        Assert.DoesNotContain(f.Store.Calls, c => c.Method == "FindBatchForUpdateAsync");
    }

    [Fact, Trait("CaseId", "RECEIPT-APPROVE-08"), Trait("Classification", "A")]
    public async Task Existing_batch_without_balance_is_rejected_before_quantity_updates()
    {
        using var f = new ReceiptFixture(); var receipt = f.Seed(); var stock = f.SeedStock(); f.Store.ExistingBalances.Clear();
        await f.Error(() => f.Approve(), "conflict", "Batch inventory balance is missing."); Assert.Equal(10m, stock.Batch.Quantity); Assert.Equal(4, stock.Batch.Version); Assert.Equal("Pending", receipt.Status);
    }

    [Fact, Trait("CaseId", "RECEIPT-APPROVE-11"), Trait("Classification", "B")]
    public async Task Approval_at_the_near_date_cutoff_marks_the_created_batch_NearExpiry()
    {
        using var f = new ReceiptFixture(); var receipt = f.Seed("Pending", Line() with { ExpirationDate = Today.AddDays(2) });
        var result = await f.Approve(); f.Approved(result, receipt);
        var batch = Assert.Single(f.Store.AddedBatches); Assert.Equal("NearExpiry", batch.ExpiryStatus); Assert.Equal(Today.AddDays(2), batch.ExpirationDate);
        Assert.Equal("WH-01-SKU-01-01012027-13012027", batch.BatchCode); Assert.Equal(3m, Assert.Single(f.Store.AddedBalances).PhysicalQuantity);
        f.Label(batch.Id, 3m);
    }

    [Fact, Trait("CaseId", "RECEIPT-APPROVE-10"), Trait("Classification", "B")]
    public async Task Receipt_that_now_expires_today_cannot_be_approved()
    {
        using var f = new ReceiptFixture(); var receipt = f.Seed("Pending", Line() with { ExpirationDate = Today });
        await f.Error(() => f.Approve(), "validation_error", "Expired goods or goods expiring today cannot be received."); Assert.Equal("Pending", receipt.Status);
    }

}
