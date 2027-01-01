using FSCM.Application.Features.QrLabels;
using FSCM.Domain.Authorization;
using static FSCM.UnitTests.QrLabels.QrFixture;
namespace FSCM.UnitTests.QrLabels;

[Trait("ProductionMethod", "QrLabelService.GenerateAsync(GenerateQrLabelData data, string operationKey, Guid userId, string role, CancellationToken cancellationToken)")]
public sealed class QrGenerationTests
{
    private static void Generated(QrFixture f, QrLabelResult result, decimal quantity = 2)
    {
        var row = Assert.Single(f.Store.AddedLabels); Assert.NotEqual(Guid.Empty, row.Id); Assert.Equal(row.Id, result.Id); Assert.Equal("TEM-001001", result.QrCode); Assert.Equal("TEM-001001", result.QrPayload); Assert.Equal(BatchId, result.BatchId); Assert.Equal(WarehouseId, result.WarehouseId); Assert.Equal("B01", result.BatchCode); Assert.Equal("SKU01", result.Sku); Assert.Equal(quantity, result.Quantity); Assert.Equal("Available", result.Status); Assert.Equal(1, result.Version); Assert.Equal("blob/new", result.BlobUrl); Assert.Equal(ReceiptId, result.GoodsReceiptId); Assert.Equal("RCPT01", result.ReceiptCode); Assert.Equal(row.Id, result.RootLabelId); Assert.Equal("TEM-001001", result.RootQrCode); Assert.Null(result.ParentLabelId); Assert.Equal(Now, result.GeneratedAt); Assert.Equal(Now, result.UpdatedAt);
        Assert.Equal(BatchId, row.BatchId); Assert.Equal(WarehouseId, row.CurrentWarehouseId); Assert.Equal(ReceiptId, row.GoodsReceiptId); Assert.Equal(row.Id, row.RootLabelId); Assert.Equal(quantity, row.Quantity); Assert.Equal("Available", row.Status); Assert.Equal("blob/new", row.BlobUrl);
        var ev = Assert.Single(f.Store.AddedEvents); Assert.Equal(row.Id, ev.BatchQrLabelId); Assert.Equal("generate-01", ev.OperationKey); Assert.Equal("Generated", ev.EventType); Assert.Equal("", ev.FromStatus); Assert.Equal("Available", ev.ToStatus); Assert.Equal(quantity, ev.Quantity); Assert.Equal(Actor, ev.PerformedByUserId); Assert.Equal(WarehouseId, ev.WarehouseId); Assert.Equal(Now, ev.OccurredAt); Assert.Null(ev.ReferenceCode); Assert.Equal("Sinh tem QR cho lô hàng", ev.Note);
        Assert.Equal(1, f.Store.Saves); Assert.Equal(10m, f.Store.Batch!.Quantity); Assert.Equal(10m, f.Store.Balance!.PhysicalQuantity); Assert.Empty(f.Renderer.Payloads); f.Tokens();
    }
    [Fact, Trait("CaseId", "QR-GENERATE-01"), Trait("Classification", "N")]
    public async Task Generation_creates_a_root_label_and_event_with_trimmed_blob_URL()
    {
        using var f = new QrFixture(); f.Store.Balance!.ReservedQuantity = 8; f.Store.Balance.AvailableQuantity = 2; Generated(f, await f.Generate(new(BatchId, 3, " blob/new ")), 3); Assert.Equal(8m, f.Store.Balance.ReservedQuantity); Assert.Equal(2m, f.Store.Balance.AvailableQuantity);
    }

    [Fact, Trait("CaseId", "QR-GENERATE-02"), Trait("Classification", "N")]
    public async Task Matching_generation_replay_returns_the_existing_label_without_save()
    {
        using var f = new QrFixture(); f.Row.Quantity = 2; f.Row.BlobUrl = "blob/new"; f.Row.Version = 1; f.Row.GeneratedAt = Now.AddMinutes(-30); f.Row.UpdatedAt = Now.AddMinutes(-30); f.Existing("generate-01", "Generated", quantity: 2); var result = await f.Generate(); Assert.Equal(Id, result.Id); Assert.Equal(2m, result.Quantity); Assert.Equal("blob/new", result.BlobUrl); f.NoWrites(); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "FindBalanceAsync");
    }

    [Fact, Trait("CaseId", "QR-GENERATE-03"), Trait("Classification", "A")]
    public async Task Unknown_batch_cannot_generate_labels()
    {
        using var f = new QrFixture(); f.Store.Batch = null; await f.Error(() => f.Generate(), "not_found", "Batch was not found.");
    }

    [Fact, Trait("CaseId", "QR-GENERATE-04"), Trait("Classification", "A")]
    public async Task Keeper_without_warehouse_scope_cannot_generate_labels()
    {
        using var f = new QrFixture(); f.Store.Accessible = false; await f.Error(() => f.Generate(), "forbidden", "You are not assigned to this warehouse.");
    }

    [Fact, Trait("CaseId", "QR-GENERATE-05"), Trait("Classification", "A")]
    public async Task Factory_carton_batches_must_keep_their_original_CID_codes()
    {
        using var f = new QrFixture(); f.Store.Batch!.FactoryProductionBatchId = Guid.NewGuid(); f.Row.QrCode = "CID-0001"; await f.Error(() => f.Generate(), "conflict", "Carton nhà máy giữ nguyên mã CID. In lại mã hiện có; không sinh mã mới tại kho.");
    }

    [Fact, Trait("CaseId", "QR-GENERATE-06"), Trait("Classification", "A")]
    public async Task Operation_key_used_for_another_action_cannot_generate_a_label()
    {
        using var f = new QrFixture(); f.Existing("generate-01", "Inspected"); await f.Error(() => f.Generate(), "conflict", "Operation key was already used for a different QR label action.");
    }

    [Fact, Trait("CaseId", "QR-GENERATE-07"), Trait("Classification", "B")]
    public async Task Zero_quantity_is_rejected_before_operation_lookup()
    {
        using var f = new QrFixture(); await f.Error(() => f.Generate(new(BatchId, 0, null)), "validation_error", "Label quantity must be a positive whole number of cartons."); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "QR-GENERATE-08"), Trait("Classification", "B")]
    public async Task Positive_half_carton_quantity_is_rejected_as_non_integral()
    {
        using var f = new QrFixture(); await f.Error(() => f.Generate(new(BatchId, .5m, null)), "validation_error", "Label quantity must be a positive whole number of cartons."); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "QR-GENERATE-09"), Trait("Classification", "B")]
    public async Task Quantity_equal_to_remaining_unlabelled_stock_is_accepted()
    {
        using var f = new QrFixture(); Generated(f, await f.Generate(new(BatchId, 6, " blob/new ")), 6);
    }

    [Fact, Trait("CaseId", "QR-GENERATE-10"), Trait("Classification", "B")]
    public async Task Quantity_one_above_remaining_unlabelled_stock_is_rejected()
    {
        using var f = new QrFixture(); await f.Error(() => f.Generate(new(BatchId, 7, null)), "conflict", "Lô hàng chỉ còn 6 thùng chưa có tem QR. Vui lòng tải lại và kiểm tra số lượng.");
    }

}

[Trait("ProductionMethod", "QrLabelService.ScanAsync(string qrCode, ScanQrLabelData data, string operationKey, Guid userId, string role, CancellationToken cancellationToken)")]
public sealed class QrInspectionTests
{
    private static void Inspected(QrFixture f, QrLabelResult result, string key = "inspect-01")
    {
        f.Detail(result, version: 3); Assert.Equal(Now, result.UpdatedAt); Assert.Equal("Available", f.Row.Status); Assert.Equal(3, f.Row.Version); Assert.Equal(Now, f.Row.UpdatedAt);
        var ev = Assert.Single(f.Store.AddedEvents); Assert.Equal(Id, ev.BatchQrLabelId); Assert.Equal(key, ev.OperationKey); Assert.Equal("Inspected", ev.EventType); Assert.Equal("Available", ev.FromStatus); Assert.Equal("Available", ev.ToStatus); Assert.Equal(4m, ev.Quantity); Assert.Equal("REF01", ev.ReferenceCode); Assert.Equal("inspected", ev.Note); Assert.Equal(Actor, ev.PerformedByUserId); Assert.Equal(Now, ev.OccurredAt);
        Assert.Equal(10m, f.Store.Batch!.Quantity); Assert.Equal(10m, f.Store.Balance!.PhysicalQuantity); Assert.Equal(0m, f.Store.Balance.ReservedQuantity); Assert.Equal(10m, f.Store.Balance.AvailableQuantity); Assert.Equal(2, f.Store.Balance.Version); Assert.Equal(1, f.Store.Saves); Assert.Empty(f.Store.AddedLabels); Assert.Empty(f.Renderer.Payloads); f.Tokens();
    }
    [Fact, Trait("CaseId", "QR-INSPECT-01"), Trait("Classification", "N")]
    public async Task Inspection_records_an_event_without_moving_the_label_or_stock()
    {
        using var f = new QrFixture(); Inspected(f, await f.Scan());
    }

    [Fact, Trait("CaseId", "QR-INSPECT-02"), Trait("Classification", "N")]
    public async Task Matching_replay_matches_the_reference_case_insensitively()
    {
        using var f = new QrFixture(); f.Row.UpdatedAt = Now.AddMinutes(-30); f.Existing("inspect-01", "Inspected", "ref01"); var result = await f.Scan(new("inspect", WarehouseId, null, " REF01 ", null, 2)); f.Detail(result); Assert.Equal(Now.AddMinutes(-30), result.UpdatedAt); f.NoWrites(); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "FindForUpdateAsync");
    }

    [Fact, Trait("CaseId", "QR-INSPECT-03"), Trait("Classification", "A")]
    public async Task Generic_issue_action_is_disabled_before_store_access()
    {
        using var f = new QrFixture(); await f.Error(() => f.Scan(new(" issue ", WarehouseId, null, null, null, 2)), "conflict", "Generic QR movement is disabled. Use the picking and shipment workflows."); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "QR-INSPECT-04"), Trait("Classification", "A")]
    public async Task Keeper_without_warehouse_scope_cannot_inspect()
    {
        using var f = new QrFixture(); f.Store.Accessible = false; await f.Error(() => f.Scan(), "forbidden", "You are not assigned to this warehouse.");
    }

    [Fact, Trait("CaseId", "QR-INSPECT-05"), Trait("Classification", "A")]
    public async Task Stale_label_version_prevents_inspection()
    {
        using var f = new QrFixture(); await f.Error(() => f.Scan(new("inspect", WarehouseId, null, null, null, 1)), "conflict", "QR label was changed by another operation. Refresh and retry."); Assert.Equal(2, f.Row.Version);
    }

    [Fact, Trait("CaseId", "QR-INSPECT-06"), Trait("Classification", "A")]
    public async Task Invalidated_label_cannot_be_inspected()
    {
        using var f = new QrFixture(); f.Row.Status = "Invalidated"; f.Row.InvalidatedAt = Now.AddMinutes(-30); await f.Error(() => f.Scan(), "conflict", "Invalidated labels cannot be inspected.");
    }

    [Fact, Trait("CaseId", "QR-INSPECT-07"), Trait("Classification", "A")]
    public async Task Even_operator_cannot_inspect_a_label_as_if_it_were_at_another_warehouse()
    {
        using var f = new QrFixture(); await f.Error(() => f.Service.ScanAsync("TEM-001000", new("inspect", Guid.Parse("ba000000-0000-0000-0000-000000000020"), null, null, null, 2), "inspect-01", Actor, SystemRoles.Operator, f.Token), "conflict", "QR label is not currently located at this warehouse.");
    }

    [Fact, Trait("CaseId", "QR-INSPECT-08"), Trait("Classification", "B")]
    public async Task One_hundred_character_operation_key_is_accepted()
    {
        using var f = new QrFixture(); var key = new string('k', 100); Inspected(f, await f.Scan(key: key), key);
    }

    [Fact, Trait("CaseId", "QR-INSPECT-09"), Trait("Classification", "B")]
    public async Task One_hundred_one_character_operation_key_is_rejected()
    {
        using var f = new QrFixture(); await f.Error(() => f.Scan(key: new string('k', 101)), "validation_error", "Idempotency-Key is required and must not exceed 100 characters."); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "QR-INSPECT-10"), Trait("Classification", "B")]
    public async Task Blank_QR_code_is_rejected_without_updating_a_label()
    {
        using var f = new QrFixture(); await f.Error(() => f.Service.ScanAsync(" ", new("inspect", WarehouseId, null, null, null, 2), "inspect-01", Actor, SystemRoles.WarehouseKeeper, f.Token), "validation_error", "QR code is required."); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "FindForUpdateAsync");
    }

}
