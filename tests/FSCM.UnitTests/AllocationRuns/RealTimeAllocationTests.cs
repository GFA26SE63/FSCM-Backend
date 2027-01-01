using FSCM.Application.Features.AllocationRuns;
namespace FSCM.UnitTests.AllocationRuns;

// Positive pricing still calls sealed AllocationPricingService. These cases isolate shortage, retry and state guards.
[Trait("ProductionMethod", "RealTimeAllocationService.AllocateAsync(Guid orderId, Guid actorUserId, CancellationToken cancellationToken)")]
public sealed class RealTimeAllocationTests
{
    private const string FailureReason = "Không thể hoàn tất phân bổ. Gửi lại yêu cầu để thử lại.";
    [Fact, Trait("CaseId", "REALTIME-ALLOCATE-01"), Trait("Classification", "N")]
    public async Task No_issuable_stock_records_the_full_shortage_without_reservations_or_quote()
    { using var f = new RealTimeCaseFixture(); await f.Allocate(); f.Shortage(); Assert.Equal(new[] { "Transaction", "Load", "AddRun", "History", "Save", "Clear" }, f.Store.Trace); }
    [Fact, Trait("CaseId", "REALTIME-ALLOCATE-02"), Trait("Classification", "N")]
    public async Task Demand_parent_is_left_to_the_delivery_planning_workflow()
    { using var f = new RealTimeCaseFixture(); f.Order.IsDemandOrder = true; await f.Allocate(); f.Skipped(); Assert.Equal("Allocating", f.Order.Status); Assert.True(f.Order.IsDemandOrder); }
    [Fact, Trait("CaseId", "REALTIME-ALLOCATE-03"), Trait("Classification", "A")]
    public async Task Three_concurrency_conflicts_mark_the_order_conflicted_instead_of_retrying_forever()
    {
        using var f = new RealTimeCaseFixture(); for (var i = 0; i < 3; i++) f.Store.TransactionFailures.Enqueue(new AllocationConcurrencyException("stock version changed"));
        await f.Allocate(); f.Marked("AllocationConflict", "Tồn kho thay đổi sau 3 lần thử. Gửi lại yêu cầu để phân bổ lại."); Assert.Equal(new[] { "Transaction", "Clear", "Transaction", "Clear", "Transaction", "Clear", "MarkFailed" }, f.Store.Trace);
    }
    [Fact, Trait("CaseId", "REALTIME-ALLOCATE-04"), Trait("Classification", "A")]
    public async Task Nonconcurrency_provider_error_marks_failure_without_retrying()
    { using var f = new RealTimeCaseFixture(); f.Store.TransactionFailures.Enqueue(new IOException("transaction unavailable")); await f.Allocate(); f.Marked("AllocationFailed", FailureReason); Assert.Equal(new[] { "Transaction", "Clear", "MarkFailed" }, f.Store.Trace); }
    [Fact, Trait("CaseId", "REALTIME-ALLOCATE-05"), Trait("Classification", "A")]
    public async Task Failure_to_persist_failed_status_is_propagated()
    {
        using var f = new RealTimeCaseFixture(); f.Store.TransactionFailures.Enqueue(new IOException("transaction unavailable")); var error = new IOException("failure status unavailable"); f.Store.MarkFailure = error;
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(f.Allocate)); f.Marked("AllocationFailed", FailureReason); Assert.Equal(new[] { "Transaction", "Clear", "MarkFailed" }, f.Store.Trace);
    }
    [Fact, Trait("CaseId", "REALTIME-ALLOCATE-06"), Trait("Classification", "A")]
    public async Task Cancellation_escapes_without_marking_a_business_failure()
    { using var f = new RealTimeCaseFixture(); f.Cancellation.Cancel(); var error = await Assert.ThrowsAsync<OperationCanceledException>(f.Allocate); Assert.Equal(f.Token, error.CancellationToken); Assert.Equal("Transaction", Assert.Single(f.Store.Trace)); Assert.Empty(f.Store.Failures); Assert.Empty(f.Store.Runs); Assert.Empty(f.Store.Histories); f.Tokens(); }
    [Fact, Trait("CaseId", "REALTIME-ALLOCATE-07"), Trait("Classification", "B")]
    public async Task Last_allowed_attempt_can_complete_after_two_conflicts()
    { using var f = new RealTimeCaseFixture(); f.Store.TransactionFailures.Enqueue(new AllocationConcurrencyException("first conflict")); f.Store.TransactionFailures.Enqueue(new AllocationConcurrencyException("second conflict")); await f.Allocate(); f.Shortage(3, 3); Assert.Equal(1, f.Store.Trace.Count(x => x == "Load")); }
    [Fact, Trait("CaseId", "REALTIME-ALLOCATE-08"), Trait("Classification", "B")]
    public async Task Missing_order_context_is_translated_into_the_current_failed_status_command()
    { using var f = new RealTimeCaseFixture(); f.Store.Context = null; await f.Allocate(); f.Marked("AllocationFailed", FailureReason); Assert.Equal(new[] { "Transaction", "Load", "Clear", "MarkFailed" }, f.Store.Trace); }
    [Fact, Trait("CaseId", "REALTIME-ALLOCATE-09"), Trait("Classification", "B")]
    public async Task Already_quoted_order_is_not_allocated_again()
    { using var f = new RealTimeCaseFixture(); f.Order.Status = "Quoted"; await f.Allocate(); f.Skipped(); Assert.Equal("Quoted", f.Order.Status); }
    [Fact, Trait("CaseId", "REALTIME-ALLOCATE-10"), Trait("Classification", "B")]
    public async Task Existing_batch_with_exactly_zero_available_stock_is_excluded_from_the_pool()
    {
        using var f = new RealTimeCaseFixture(); var batch = Guid.Parse("ca100000-0000-0000-0000-000000000006"); var warehouse = Guid.Parse("ca100000-0000-0000-0000-000000000007");
        f.Store.Context = f.Store.Context! with { Candidates = [new(new FSCM.Domain.Entities.Batch { Id = batch, ProductId = RealTimeCaseFixture.Product, WarehouseId = warehouse, BatchCode = "B01", ExpirationDate = new(2027, 1, 20), Quantity = 5 },
            new FSCM.Domain.Entities.InventoryBalance { BatchId = batch, PhysicalQuantity = 5, ReservedQuantity = 5, AvailableQuantity = 0 },
            new FSCM.Domain.Entities.Warehouse { Id = warehouse, Code = "WH-01", IsActive = true },
            new FSCM.Domain.Entities.Product { Id = RealTimeCaseFixture.Product, Sku = "SKU001", Name = "Milk", ShelfLifeHours = 240, Status = "Published" }, null, null)] };
        await f.Allocate(); f.Shortage(excluded: 1);
        using var json = System.Text.Json.JsonDocument.Parse(Assert.Single(f.Store.Runs).AlgorithmSettings); var excluded = json.RootElement.GetProperty("lines")[0].GetProperty("excluded")[0];
        Assert.Equal(batch, excluded.GetProperty("batchId").GetGuid()); Assert.Equal("B01", excluded.GetProperty("batchCode").GetString()); Assert.Equal(warehouse, excluded.GetProperty("warehouseId").GetGuid()); Assert.Equal("WH-01", excluded.GetProperty("warehouseCode").GetString()); Assert.Equal("Pool", excluded.GetProperty("stage").GetString()); Assert.False(excluded.GetProperty("passed").GetBoolean()); Assert.Equal("NoRemainingQuantity", excluded.GetProperty("reason").GetString()); Assert.Equal(0m, excluded.GetProperty("availableQuantity").GetDecimal()); Assert.Equal(new DateTimeOffset(2027, 1, 20, 17, 0, 0, TimeSpan.Zero), excluded.GetProperty("expiresAt").GetDateTimeOffset());
        Assert.Equal(5, Assert.Single(f.Store.Context.Candidates).Balance.ReservedQuantity); Assert.Equal(0, Assert.Single(f.Store.Context.Candidates).Balance.AvailableQuantity);
    }
}
