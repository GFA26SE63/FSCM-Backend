using FSCM.Application.Features.QrLabels;
using FSCM.Domain.Authorization;
using static FSCM.UnitTests.QrLabels.QrFixture;
namespace FSCM.UnitTests.QrLabels;

[Trait("ProductionMethod", "QrLabelService.GetGenerationCapacityAsync(Guid batchId, Guid userId, string role, CancellationToken cancellationToken)")]
public sealed class QrGenerationCapacityTests
{
    private static Task<QrGenerationCapacityResult> Read(QrFixture f) => f.Service.GetGenerationCapacityAsync(BatchId, Actor, SystemRoles.WarehouseKeeper, f.Token);
    private static void Capacity(QrFixture f, QrGenerationCapacityResult result, decimal physical = 10, decimal labelled = 4, decimal unlabelled = 6)
    { Assert.Equal(new QrGenerationCapacityResult(BatchId, physical, labelled, unlabelled), result); f.NoWrites(); Assert.Empty(f.Renderer.Payloads); }
    [Fact, Trait("CaseId", "QR-GENERATION-CAPACITY-01"), Trait("Classification", "N")]
    public async Task Capacity_is_the_physical_stock_less_existing_active_labels()
    {
        using var f = new QrFixture(); f.Store.Balance!.ReservedQuantity = 8; f.Store.Balance.AvailableQuantity = 2; Capacity(f, await Read(f));
    }

    [Fact, Trait("CaseId", "QR-GENERATION-CAPACITY-02"), Trait("Classification", "A")]
    public async Task Unknown_batch_is_reported_before_stock_queries()
    {
        using var f = new QrFixture(); f.Store.Batch = null; await f.Error(() => Read(f), "not_found", "Batch was not found."); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "FindBalanceAsync");
    }

    [Fact, Trait("CaseId", "QR-GENERATION-CAPACITY-03"), Trait("Classification", "A")]
    public async Task Keeper_without_warehouse_scope_cannot_read_capacity()
    {
        using var f = new QrFixture(); f.Store.Accessible = false; await f.Error(() => Read(f), "forbidden", "You are not assigned to this warehouse.");
    }

    [Fact, Trait("CaseId", "QR-GENERATION-CAPACITY-04"), Trait("Classification", "A")]
    public async Task Missing_inventory_balance_is_a_conflict()
    {
        using var f = new QrFixture(); f.Store.Balance = null; await f.Error(() => Read(f), "conflict", "Batch inventory balance was not found."); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "SumActiveQuantityAsync");
    }

    [Fact, Trait("CaseId", "QR-GENERATION-CAPACITY-05"), Trait("Classification", "A")]
    public async Task Balance_lookup_failure_is_propagated()
    {
        using var f = new QrFixture(); var error = new IOException("balance unavailable"); f.Store.FailingMethod = "FindBalanceAsync"; f.Store.Failure = error; Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => Read(f))); f.NoWrites();
    }

    [Fact, Trait("CaseId", "QR-GENERATION-CAPACITY-06"), Trait("Classification", "A")]
    public async Task Active_label_sum_failure_is_propagated()
    {
        using var f = new QrFixture(); var error = new IOException("label sum unavailable"); f.Store.FailingMethod = "SumActiveQuantityAsync"; f.Store.Failure = error; Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => Read(f))); f.NoWrites();
    }

    [Fact, Trait("CaseId", "QR-GENERATION-CAPACITY-07"), Trait("Classification", "B")]
    public async Task No_active_labels_leaves_all_physical_stock_unlabelled()
    {
        using var f = new QrFixture(); f.Store.Labels.Clear(); Capacity(f, await Read(f), labelled: 0, unlabelled: 10);
    }

    [Fact, Trait("CaseId", "QR-GENERATION-CAPACITY-08"), Trait("Classification", "B")]
    public async Task Fully_labelled_stock_has_zero_remaining_capacity()
    {
        using var f = new QrFixture(); f.Row.Quantity = 10; Capacity(f, await Read(f), labelled: 10, unlabelled: 0);
    }

    [Fact, Trait("CaseId", "QR-GENERATION-CAPACITY-09"), Trait("Classification", "B")]
    public async Task Overlabelled_stock_is_reported_with_capacity_clamped_to_zero()
    {
        using var f = new QrFixture(); f.Row.Quantity = 11; Capacity(f, await Read(f), labelled: 11, unlabelled: 0);
    }

    [Fact, Trait("CaseId", "QR-GENERATION-CAPACITY-10"), Trait("Classification", "B")]
    public async Task Empty_depleted_batch_has_zero_capacity()
    {
        using var f = new QrFixture(); f.Store.Batch!.Quantity = 0; f.Store.Batch.StockStatus = "Depleted"; f.Store.Balance!.PhysicalQuantity = 0; f.Store.Balance.AvailableQuantity = 0; f.Store.Labels.Clear(); Capacity(f, await Read(f), 0, 0, 0);
    }

}
