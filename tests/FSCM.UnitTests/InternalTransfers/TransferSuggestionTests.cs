using FSCM.Application.Features.InternalTransfers;
using static FSCM.UnitTests.InternalTransfers.TransferFixture;
namespace FSCM.UnitTests.InternalTransfers;

[Trait("ProductionMethod", "InternalTransferService.GetSuggestionsAsync(Guid? destinationWarehouseId, Guid? productId, CancellationToken cancellationToken)")]
public sealed class TransferSuggestionTests
{
    private static void Header(InternalTransferSuggestionResult result, Guid? source = null, string code = "SC01", decimal quantity = 35)
    {
        Assert.Equal(source ?? SourceId, result.SourceWarehouseId); Assert.Equal(code, result.SourceWarehouseCode); Assert.Equal(DestinationId, result.DestinationWarehouseId); Assert.Equal("RG01", result.DestinationWarehouseCode); Assert.Equal(ProductId, result.ProductId); Assert.Equal("SKU01", result.Sku); Assert.Equal("Milk", result.ProductName); Assert.Equal(35m, result.MinimumStockQuantity); Assert.Equal(0m, result.DestinationAvailableQuantity); Assert.Equal(quantity, result.SuggestedQuantity);
    }
    [Fact, Trait("CaseId", "TRANSFER-SUGGESTIONS-01"), Trait("Classification", "N")]
    public async Task Suggestions_use_earliest_expiry_first_and_stop_at_the_shortage()
    {
        using var f = new TransferFixture(); var result = Assert.Single(await f.Suggestions()); Header(result); Assert.Equal(new[] { new TransferSuggestionBatchResult(NearId, "B01", Today.AddDays(1), 10, 10), new TransferSuggestionBatchResult(FarId, "B02", Today.AddDays(5), 30, 25) }, result.FefoBatches); f.NoWrites();
    }

    [Fact, Trait("CaseId", "TRANSFER-SUGGESTIONS-02"), Trait("Classification", "N")]
    public async Task Largest_available_source_is_chosen_before_FEFO_selection()
    {
        using var f = new TransferFixture(); var source = new FSCM.Domain.Entities.Warehouse { Id = Guid.NewGuid(), Code = "SC02", Name = "Second source", IsActive = true }; f.Store.Warehouses.Add(source); var batch = Guid.NewGuid(); f.Store.Inventory.Add(f.Position(batch, "B03", 50, Today.AddDays(3), source)); var result = Assert.Single(await f.Suggestions()); Header(result, source.Id, "SC02"); Assert.Equal(new TransferSuggestionBatchResult(batch, "B03", Today.AddDays(3), 50, 35), Assert.Single(result.FefoBatches)); f.NoWrites();
    }

    [Fact, Trait("CaseId", "TRANSFER-SUGGESTIONS-03"), Trait("Classification", "N")]
    public async Task Equal_source_stock_is_tied_by_warehouse_code_ordinally()
    {
        using var f = new TransferFixture(); var source = new FSCM.Domain.Entities.Warehouse { Id = Guid.NewGuid(), Code = "AA01", Name = "Tie source", IsActive = true }; f.Store.Warehouses.Add(source); var batch = Guid.NewGuid(); f.Store.Inventory.Add(f.Position(batch, "B03", 40, Today.AddDays(3), source)); var result = Assert.Single(await f.Suggestions()); Header(result, source.Id, "AA01"); Assert.Equal(35m, Assert.Single(result.FefoBatches).SuggestedQuantity); f.NoWrites();
    }

    [Fact, Trait("CaseId", "TRANSFER-SUGGESTIONS-04"), Trait("Classification", "N")]
    public async Task Product_filter_excludes_other_products_from_the_calculation()
    {
        using var f = new TransferFixture(); var other = new FSCM.Domain.Entities.Product { Id = Guid.NewGuid(), Sku = "SKU002", Name = "Other", Status = "Published", ProductCategoryId = f.Product.ProductCategoryId }; f.Store.Inventory.Add(f.Position(Guid.NewGuid(), "B03", 100, Today.AddDays(3), product: other)); var result = Assert.Single(await f.Suggestions(ProductId)); Header(result); Assert.Equal(new[] { 10m, 25m }, result.FefoBatches.Select(b => b.SuggestedQuantity)); f.NoWrites();
    }

    [Fact, Trait("CaseId", "TRANSFER-SUGGESTIONS-05"), Trait("Classification", "A")]
    public async Task Inventory_provider_failure_is_propagated_before_warehouse_query()
    {
        using var f = new TransferFixture(); var error = new IOException("inventory unavailable"); f.Store.FailingMethod = "ListSuggestionInventoryAsync"; f.Store.Failure = error; Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.Suggestions())); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "ListActiveRegionalWarehousesAsync"); f.NoWrites();
    }

    [Fact, Trait("CaseId", "TRANSFER-SUGGESTIONS-06"), Trait("Classification", "B")]
    public async Task Destination_at_the_threshold_needs_no_transfer()
    {
        using var f = new TransferFixture(); f.Store.Inventory.Add(f.Position(Guid.NewGuid(), "REG01", 35, Today.AddDays(3), f.Destination)); Assert.Empty(await f.Suggestions()); f.NoWrites();
    }

    [Fact, Trait("CaseId", "TRANSFER-SUGGESTIONS-07"), Trait("Classification", "B")]
    public async Task Batch_expiring_today_is_still_eligible()
    {
        using var f = new TransferFixture(); f.Store.Inventory.RemoveAt(1); f.Store.Inventory[0].Batch.ExpirationDate = Today; var result = Assert.Single(await f.Suggestions()); Header(result, quantity: 10); Assert.Equal(new TransferSuggestionBatchResult(NearId, "B01", Today, 10, 10), Assert.Single(result.FefoBatches)); f.NoWrites();
    }

    [Fact, Trait("CaseId", "TRANSFER-SUGGESTIONS-08"), Trait("Classification", "B")]
    public async Task Batch_expired_yesterday_is_excluded()
    {
        using var f = new TransferFixture(); f.Store.Inventory.RemoveAt(1); f.Store.Inventory[0].Batch.ExpirationDate = Today.AddDays(-1); Assert.Empty(await f.Suggestions()); f.NoWrites();
    }

    [Fact, Trait("CaseId", "TRANSFER-SUGGESTIONS-09"), Trait("Classification", "B")]
    public async Task Zero_available_source_stock_produces_no_suggestion()
    {
        using var f = new TransferFixture(); f.Store.Inventory.Clear(); f.Store.Inventory.Add(f.Position(NearId, "B01", 0, Today.AddDays(1))); Assert.Empty(await f.Suggestions()); f.NoWrites();
    }

    [Fact, Trait("CaseId", "TRANSFER-SUGGESTIONS-10"), Trait("Classification", "B")]
    public async Task Insufficient_source_stock_is_suggested_only_up_to_available_quantity()
    {
        using var f = new TransferFixture(); f.Store.Inventory.RemoveAt(1); var result = Assert.Single(await f.Suggestions()); Header(result, quantity: 10); Assert.Equal(new TransferSuggestionBatchResult(NearId, "B01", Today.AddDays(1), 10, 10), Assert.Single(result.FefoBatches)); f.NoWrites();
    }

}
