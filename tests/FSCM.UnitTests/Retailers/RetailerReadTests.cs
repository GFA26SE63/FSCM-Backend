using FSCM.Application.Features.Retailers;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;
using static FSCM.UnitTests.Retailers.RetailerFixture;

namespace FSCM.UnitTests.Retailers;

[Trait("ProductionMethod", "RetailerService.ListAsync(Guid actorUserId, string actorRole, string? status, CancellationToken cancellationToken)")]
public sealed class RetailerListTests
{
    [Fact, Trait("CaseId", "RETAILER-SERVICE-LIST-01"), Trait("Classification", "N")]
    public async Task Status_filter_is_trimmed_and_canonicalized_before_the_scoped_list_query()
    {
        using var f = new RetailerFixture(RetailerStatuses.Active); var result = Assert.Single(await f.List(" active ")); f.ReadDetails(result); Assert.Equal((Actor, SystemRoles.Sales, RetailerStatuses.Active), f.Store.Calls[0].Argument);
    }

    [Fact, Trait("CaseId", "RETAILER-SERVICE-LIST-02"), Trait("Classification", "N")]
    public async Task MLOR_rows_for_multiple_retailers_are_loaded_in_one_batch()
    {
        using var f = new RetailerFixture(RetailerStatuses.Active); var other = f.Other(); var result = await f.List(); Assert.Equal(new[] { Id, other.Retailer.Id }, result.Select(r => r.Id));
        var lookup = Assert.Single(f.Store.Calls.Where(c => c.Method == "ListMlorDeclarationsAsync")); var input = Assert.IsType<(Guid[], bool, bool)>(lookup.Argument); Assert.Equal(new[] { Id, other.Retailer.Id }, input.Item1); Assert.False(input.Item2); Assert.False(input.Item3); Assert.Single(result.First().MlorDeclarations); Assert.Empty(result.Last().MlorDeclarations); f.NoWrites();
    }

    [Fact, Trait("CaseId", "RETAILER-SERVICE-LIST-03"), Trait("Classification", "N")]
    public async Task MLOR_output_is_sorted_by_scope_before_SKU_key()
    {
        using var f = new RetailerFixture(RetailerStatuses.Active); f.Mlor(product: ProductId, ratio: .5m); var result = Assert.Single(await f.List()); Assert.Equal(new[] { "Category", "Sku" }, result.MlorDeclarations.Select(m => m.Scope)); Assert.Equal(new[] { .25m, .5m }, result.MlorDeclarations.Select(m => m.MinimumLifeRatio)); Assert.True(result.CanSubmitForReview); f.NoWrites();
    }

    [Fact, Trait("CaseId", "RETAILER-SERVICE-LIST-04"), Trait("Classification", "A")]
    public async Task Unknown_status_is_rejected_before_the_provider_is_called()
    {
        using var f = new RetailerFixture(RetailerStatuses.Active); await f.Error(() => f.List("Invented"), "validation_error", "Retailer status is invalid."); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "RETAILER-SERVICE-LIST-05"), Trait("Classification", "A")]
    public async Task Scoped_list_provider_failure_is_preserved()
    {
        using var f = new RetailerFixture(RetailerStatuses.Active); var failure = new IOException("retailer read failed"); f.Store.Failure = failure; f.Store.FailingMethod = "ListAsync"; Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => f.List())); f.NoWrites();
    }

    [Fact, Trait("CaseId", "RETAILER-SERVICE-LIST-06"), Trait("Classification", "A")]
    public async Task MLOR_batch_lookup_failure_is_preserved()
    {
        using var f = new RetailerFixture(RetailerStatuses.Active); var failure = new IOException("retailer read failed"); f.Store.Failure = failure; f.Store.FailingMethod = "ListMlorDeclarationsAsync"; Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => f.List())); f.NoWrites();
    }

    [Fact, Trait("CaseId", "RETAILER-SERVICE-LIST-07"), Trait("Classification", "B")]
    public async Task Zero_visible_retailers_returns_empty_without_an_MLOR_query()
    {
        using var f = new RetailerFixture(RetailerStatuses.Active); f.Store.Row = null; Assert.Empty(await f.List()); Assert.Single(f.Store.Calls); f.NoWrites();
    }

    [Fact, Trait("CaseId", "RETAILER-SERVICE-LIST-08"), Trait("Classification", "B")]
    public async Task Zero_MLOR_entries_produces_an_empty_collection_and_false_submission_flag()
    {
        using var f = new RetailerFixture(RetailerStatuses.Active); f.Store.Mlors.Clear(); var result = Assert.Single(await f.List()); Assert.Empty(result.MlorDeclarations); Assert.False(result.CanSubmitForReview); f.NoWrites();
    }

    [Fact, Trait("CaseId", "RETAILER-SERVICE-LIST-09"), Trait("Classification", "B")]
    public async Task Null_financial_declaration_values_are_projected_as_zero()
    {
        using var f = new RetailerFixture(RetailerStatuses.Active); f.Row.ForecastRevenue = null; f.Row.StoreSizeSquareMeters = null; f.Row.PurchasingCapacity = null; var result = Assert.Single(await f.List()); Assert.Equal(0m, result.ForecastRevenue); Assert.Equal(0m, result.StoreSizeSquareMeters); Assert.Equal(0m, result.PurchasingCapacity); Assert.Equal(0m, result.GeneralInformation.ForecastRevenue); f.NoWrites();
    }

    [Fact, Trait("CaseId", "RETAILER-SERVICE-LIST-10"), Trait("Classification", "B")]
    public async Task First_location_version_is_projected_in_both_detail_and_general_information()
    {
        using var f = new RetailerFixture(RetailerStatuses.Active); f.Store.Location = new MapLocation { Id = Guid.NewGuid(), RetailerId = Id, Latitude = 0, Longitude = 0, Version = 1, Provider = "Manual", ProviderPlaceId = "POINT" }; var result = Assert.Single(await f.List()); Assert.Equal(1, result.LocationVersion); Assert.Equal(0m, result.Latitude); Assert.Equal(0m, result.Longitude); Assert.Equal("POINT", result.ProviderPlaceId); Assert.Equal(1, result.GeneralInformation.LocationVersion); f.NoWrites();
    }

}

[Trait("ProductionMethod", "RetailerService.GetAsync(Guid retailerId, Guid actorUserId, string actorRole, CancellationToken cancellationToken)")]
public sealed class RetailerGetTests
{
    [Fact, Trait("CaseId", "RETAILER-SERVICE-GET-01"), Trait("Classification", "N")]
    public async Task Visible_retailer_detail_includes_its_sales_history()
    {
        using var f = new RetailerFixture(RetailerStatuses.Active); var result = await f.Read(); f.ReadDetails(result); var history = Assert.Single(result.SalesHistory!); Assert.Equal(Actor, history.SalesUserId); Assert.Equal("Sales person", history.SalesName); Assert.False(history.IsActive);
        Assert.Equal(new[] { "ListAsync", "ListMlorDeclarationsAsync", "ListSalesHistoryAsync" }, f.Store.Calls.Select(c => c.Method));
    }

    [Fact, Trait("CaseId", "RETAILER-SERVICE-GET-02"), Trait("Classification", "N")]
    public async Task Stored_storefront_key_is_translated_through_the_storage_read_URL_adapter()
    {
        using var f = new RetailerFixture(RetailerStatuses.Active); f.Row.StorefrontImageBlobKey = "storefront/photo"; var result = await f.Read(); f.ReadDetails(result); Assert.Equal("https://fake.blob/RetailerStorefront/storefront/photo?sig=test", result.StorefrontImageUrl); Assert.Empty(f.Images.Blobs);
    }

    [Fact, Trait("CaseId", "RETAILER-SERVICE-GET-03"), Trait("Classification", "N")]
    public async Task Detail_MLOR_declarations_keep_scope_order_and_version_snapshots()
    {
        using var f = new RetailerFixture(RetailerStatuses.Active); f.Mlor(product: ProductId, ratio: .5m); var result = await f.Read(); Assert.Equal(new[] { "Category", "Sku" }, result.MlorDeclarations.Select(m => m.Scope)); Assert.All(result.MlorDeclarations, m => Assert.Equal(2, m.Version)); Assert.Equal(new[] { .25m, .5m }, result.MlorDeclarations.Select(m => m.MinimumLifeRatio)); f.NoWrites();
    }

    [Fact, Trait("CaseId", "RETAILER-SERVICE-GET-04"), Trait("Classification", "A")]
    public async Task Missing_visible_retailer_is_reported_before_MLOR_or_history_queries()
    {
        using var f = new RetailerFixture(RetailerStatuses.Active); f.Store.Row = null; await f.Error(() => f.Read(), "not_found", "Retailer was not found."); Assert.Single(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "RETAILER-SERVICE-GET-05"), Trait("Classification", "A")]
    public async Task Visibility_query_failure_is_preserved()
    {
        using var f = new RetailerFixture(RetailerStatuses.Active); var failure = new IOException("retailer read failed"); f.Store.Failure = failure; f.Store.FailingMethod = "ListAsync"; Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => f.Read())); f.NoWrites();
    }

    [Fact, Trait("CaseId", "RETAILER-SERVICE-GET-06"), Trait("Classification", "A")]
    public async Task Detail_MLOR_lookup_failure_is_preserved()
    {
        using var f = new RetailerFixture(RetailerStatuses.Active); var failure = new IOException("retailer read failed"); f.Store.Failure = failure; f.Store.FailingMethod = "ListMlorDeclarationsAsync"; Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => f.Read())); f.NoWrites();
    }

    [Fact, Trait("CaseId", "RETAILER-SERVICE-GET-07"), Trait("Classification", "A")]
    public async Task Sales_history_lookup_failure_is_preserved()
    {
        using var f = new RetailerFixture(RetailerStatuses.Active); var failure = new IOException("retailer read failed"); f.Store.Failure = failure; f.Store.FailingMethod = "ListSalesHistoryAsync"; Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => f.Read())); f.NoWrites();
    }

    [Fact, Trait("CaseId", "RETAILER-SERVICE-GET-08"), Trait("Classification", "B")]
    public async Task Zero_MLOR_entries_does_not_hide_an_otherwise_visible_retailer()
    {
        using var f = new RetailerFixture(RetailerStatuses.Active); f.Store.Mlors.Clear(); var result = await f.Read(); Assert.Equal(Id, result.Id); Assert.Empty(result.MlorDeclarations); Assert.False(result.CanSubmitForReview); Assert.Single(result.SalesHistory!); f.NoWrites();
    }

    [Fact, Trait("CaseId", "RETAILER-SERVICE-GET-09"), Trait("Classification", "B")]
    public async Task Null_optional_amounts_are_zero_in_the_returned_detail()
    {
        using var f = new RetailerFixture(RetailerStatuses.Active); f.Row.ForecastRevenue = null; f.Row.StoreSizeSquareMeters = null; f.Row.PurchasingCapacity = null; var result = await f.Read(); Assert.Equal(0m, result.ForecastRevenue); Assert.Equal(0m, result.StoreSizeSquareMeters); Assert.Equal(0m, result.PurchasingCapacity); Assert.Equal(0m, result.GeneralInformation.PurchasingCapacity); f.NoWrites();
    }

    [Fact, Trait("CaseId", "RETAILER-SERVICE-GET-10"), Trait("Classification", "B")]
    public async Task First_location_version_is_returned_without_recomputing_geocoding()
    {
        using var f = new RetailerFixture(RetailerStatuses.Active); f.Store.Location = new MapLocation { Id = Guid.NewGuid(), RetailerId = Id, Latitude = 0, Longitude = 0, Version = 1, Provider = "Manual", ProviderPlaceId = "POINT" }; var result = await f.Read(); Assert.Equal(1, result.LocationVersion); Assert.Equal(0m, result.Latitude); Assert.Equal(0m, result.Longitude); Assert.Equal("POINT", result.ProviderPlaceId); Assert.Equal("Manual", f.Store.Location.Provider); Assert.Empty(f.Store.AddedLocations); f.NoWrites();
    }

}

[Trait("ProductionMethod", "RetailerService.SearchAsync(Guid actorUserId, string actorRole, string? status, string? search, string? scope, int page, int pageSize, CancellationToken cancellationToken, Guid[]? ids = null)")]
public sealed class RetailerSearchTests
{
    [Fact, Trait("CaseId", "RETAILER-SERVICE-SEARCH-01"), Trait("Classification", "N")]
    public async Task Trimmed_case_insensitive_address_search_selects_the_matching_store()
    {
        using var f = new RetailerFixture(RetailerStatuses.Active); var other = f.Other(); var result = await f.Search(text: " SOUTH "); Assert.Equal(1, result.TotalCount); var row = Assert.Single(result.Items); Assert.Equal(other.Retailer.Id, row.Id); Assert.Equal("South shop", row.Name); Assert.Equal(1, result.Page); Assert.Equal(20, result.PageSize); f.NoWrites();
    }

    [Fact, Trait("CaseId", "RETAILER-SERVICE-SEARCH-02"), Trait("Classification", "N")]
    public async Task Mine_scope_keeps_only_declarations_created_by_the_actor()
    {
        using var f = new RetailerFixture(RetailerStatuses.Active); f.Other(); var result = await f.Search(scope: "MiNe"); Assert.Equal(1, result.TotalCount); Assert.Equal(Id, Assert.Single(result.Items).Id); Assert.Equal(Actor, Assert.Single(result.Items).DeclaredByUserId); f.NoWrites();
    }

    [Fact, Trait("CaseId", "RETAILER-SERVICE-SEARCH-03"), Trait("Classification", "N")]
    public async Task Selected_IDs_are_deduplicated_before_the_provider_and_status_is_applied_afterwards()
    {
        using var f = new RetailerFixture(RetailerStatuses.Active); var other = f.Other(status: RetailerStatuses.Inactive); var result = await f.Search(status: " inactive ", ids: [other.Retailer.Id, other.Retailer.Id, Id]);
        Assert.Equal(1, result.TotalCount); Assert.Equal(other.Retailer.Id, Assert.Single(result.Items).Id); Assert.Equal(RetailerStatuses.Inactive, Assert.Single(result.Items).Status);
        var call = f.Store.Calls.Single(c => c.Method == "ListSelectedAsync"); var input = Assert.IsType<(Guid, string, Guid[])>(call.Argument); Assert.Equal(Actor, input.Item1); Assert.Equal(SystemRoles.Sales, input.Item2); Assert.Equal(new[] { other.Retailer.Id, Id }, input.Item3); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "ListAsync"); f.NoWrites();
    }

    [Fact, Trait("CaseId", "RETAILER-SERVICE-SEARCH-04"), Trait("Classification", "A")]
    public async Task Unknown_status_is_rejected_before_loading_visible_stores()
    {
        using var f = new RetailerFixture(RetailerStatuses.Active); await f.Error(() => f.Search(status: "Invented"), "validation_error", "Retailer status is invalid."); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "RETAILER-SERVICE-SEARCH-05"), Trait("Classification", "A")]
    public async Task Unsupported_scope_is_rejected_before_loading_visible_stores()
    {
        using var f = new RetailerFixture(RetailerStatuses.Active); await f.Error(() => f.Search(scope: "all"), "validation_error", "Scope must be 'mine' when provided."); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "RETAILER-SERVICE-SEARCH-06"), Trait("Classification", "A")]
    public async Task Search_provider_failure_is_preserved()
    {
        using var f = new RetailerFixture(RetailerStatuses.Active); var failure = new IOException("retailer read failed"); f.Store.Failure = failure; f.Store.FailingMethod = "ListAsync"; Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => f.Search())); f.NoWrites();
    }

    [Fact, Trait("CaseId", "RETAILER-SERVICE-SEARCH-07"), Trait("Classification", "B")]
    public async Task Page_zero_is_rejected_before_provider_access()
    {
        using var f = new RetailerFixture(RetailerStatuses.Active); await f.Error(() => f.Search(page: 0), "validation_error", "Page must be at least 1 and page size must be between 1 and 100."); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "RETAILER-SERVICE-SEARCH-08"), Trait("Classification", "B")]
    public async Task Maximum_page_size_100_is_accepted_with_the_actual_available_rows()
    {
        using var f = new RetailerFixture(RetailerStatuses.Active); f.Other(); var result = await f.Search(size: 100); Assert.Equal(100, result.PageSize); Assert.Equal(2, result.TotalCount); Assert.Equal(2, result.Items.Count); Assert.Equal(new[] { "00000001", "00000002" }, result.Items.Select(r => r.Code)); f.NoWrites();
    }

    [Fact, Trait("CaseId", "RETAILER-SERVICE-SEARCH-09"), Trait("Classification", "B")]
    public async Task Raw_ID_count_101_is_rejected_even_if_all_IDs_are_duplicates()
    {
        using var f = new RetailerFixture(RetailerStatuses.Active); await f.Error(() => f.Search(ids: Enumerable.Repeat(Id, 101).ToArray()), "validation_error", "At most 100 retailer IDs may be requested."); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "RETAILER-SERVICE-SEARCH-10"), Trait("Classification", "B")]
    public async Task Page_after_the_last_full_page_is_empty_and_preserves_the_filtered_total()
    {
        using var f = new RetailerFixture(RetailerStatuses.Active); f.Other(); var result = await f.Search(page: 2, size: 2); Assert.Empty(result.Items); Assert.Equal(2, result.TotalCount); Assert.Equal(2, result.Page); Assert.Equal(2, result.PageSize); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "ListMlorDeclarationsAsync"); f.NoWrites();
    }

}
