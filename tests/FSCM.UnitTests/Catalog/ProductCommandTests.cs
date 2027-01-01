using FSCM.Application.Features.Catalog;
using static FSCM.UnitTests.Catalog.CategoryFixture;
using static FSCM.UnitTests.Catalog.ProductFixture;

namespace FSCM.UnitTests.Catalog;

[Trait("ProductionMethod", "CatalogService.CreateProductAsync(CreateProductData data, CancellationToken cancellationToken)")]
public sealed class ProductCreateTests
{
    [Fact, Trait("CaseId", "PRODUCT-CREATE-01"), Trait("Classification", "N")]
    public async Task New_SKU_is_normalized_and_created_as_draft_with_an_initial_price()
    {
        using var f = new ProductFixture(); f.Created(await f.Create());
        Assert.Equal("SKU002", f.Store.Calls.Single(c => c.Method == "FindProductBySkuAsync").Argument);
    }

    [Fact, Trait("CaseId", "PRODUCT-CREATE-02"), Trait("Classification", "N")]
    public async Task Draft_can_be_created_without_an_initial_price()
    {
        using var f = new ProductFixture(); f.Created(await f.Create(Input() with { InitialUnitPrice = null }), price: null);
    }

    [Fact, Trait("CaseId", "PRODUCT-CREATE-03"), Trait("Classification", "A")]
    public async Task Existing_SKU_is_rejected_before_category_lookup()
    {
        using var f = new ProductFixture(); f.Seed(sku: "SKU002"); await f.Error(() => f.Create(), "conflict", "SKU 'SKU002' already exists."); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "FindCategoryAsync");
    }

    [Fact, Trait("CaseId", "PRODUCT-CREATE-04"), Trait("Classification", "A")]
    public async Task Inactive_category_prevents_product_and_price_creation()
    {
        using var f = new ProductFixture(); f.Category.IsActive = false; await f.Error(() => f.Create(), "validation_error", "The product category must be active.");
    }

    [Fact, Trait("CaseId", "PRODUCT-CREATE-05"), Trait("Classification", "B")]
    public async Task SKU_with_only_two_digits_is_rejected_before_store_access()
    {
        using var f = new ProductFixture(); await f.Error(() => f.Create(Input() with { Sku = "SKU02" }), "validation_error", "SKU must use the SKU000 format."); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "PRODUCT-CREATE-06"), Trait("Classification", "B")]
    public async Task Zero_shelf_life_is_rejected()
    {
        using var f = new ProductFixture(); await f.Error(() => f.Create(Input() with { ShelfLifeHours = 0 }), "validation_error", "Shelf life must be greater than zero hours."); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "PRODUCT-CREATE-07"), Trait("Classification", "B")]
    public async Task Zero_near_date_threshold_is_accepted_for_positive_shelf_life()
    {
        using var f = new ProductFixture(); f.Created(await f.Create(Input() with { NearDateThresholdHours = 0 }), near: 0);
    }

    [Fact, Trait("CaseId", "PRODUCT-CREATE-08"), Trait("Classification", "B")]
    public async Task Near_date_threshold_equal_to_shelf_life_is_rejected()
    {
        using var f = new ProductFixture(); await f.Error(() => f.Create(Input() with { NearDateThresholdHours = 120 }), "validation_error", "Near-date threshold must be non-negative and less than shelf life."); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "PRODUCT-CREATE-09"), Trait("Classification", "B")]
    public async Task Three_decimal_place_initial_price_is_rejected()
    {
        using var f = new ProductFixture(); await f.Error(() => f.Create(Input() with { InitialUnitPrice = 1.001m }), "validation_error", "Unit price cannot exceed 9,999,999,999,999,999.99 and must use at most two decimal places."); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "PRODUCT-CREATE-10"), Trait("Classification", "B")]
    public async Task Maximum_supported_initial_price_is_preserved_exactly()
    {
        using var f = new ProductFixture(); f.Created(await f.Create(Input() with { InitialUnitPrice = 9_999_999_999_999_999.99m }), price: 9_999_999_999_999_999.99m);
    }

}

[Trait("ProductionMethod", "CatalogService.UpdateProductAsync(Guid productId, UpdateProductData data, CancellationToken cancellationToken)")]
public sealed class ProductUpdateTests
{
    [Fact, Trait("CaseId", "PRODUCT-UPDATE-01"), Trait("Classification", "N")]
    public async Task Draft_master_fields_are_normalized_without_changing_SKU_or_creation_time()
    {
        using var f = new ProductFixture(); var product = f.Seed(); f.Updated(await f.Update(), product);
    }

    [Fact, Trait("CaseId", "PRODUCT-UPDATE-02"), Trait("Classification", "N")]
    public async Task Draft_can_be_moved_to_another_active_category()
    {
        using var f = new ProductFixture(); var product = f.Seed(); f.Store.Rows.Add(new() { Id = ParentId, Code = "CAT-10", Name = "New category", IsActive = true });
        f.Updated(await f.Update(UpdateInput() with { ProductCategoryId = ParentId }), product, categoryId: ParentId);
    }

    [Fact, Trait("CaseId", "PRODUCT-UPDATE-03"), Trait("Classification", "A")]
    public async Task Unknown_product_is_rejected_before_validation()
    {
        using var f = new ProductFixture(); await f.Error(() => f.Update(), "not_found", "Product was not found."); Assert.Equal("FindProductAsync", Assert.Single(f.Store.Calls).Method);
    }

    [Fact, Trait("CaseId", "PRODUCT-UPDATE-04"), Trait("Classification", "A")]
    public async Task Published_product_cannot_be_edited()
    {
        using var f = new ProductFixture(); var product = f.Seed("Published"); await f.Error(() => f.Update(), "invalid_transition", "Only Draft products can be edited."); f.Unchanged(product, "Published");
    }

    [Fact, Trait("CaseId", "PRODUCT-UPDATE-05"), Trait("Classification", "A")]
    public async Task Inactive_destination_category_does_not_change_product()
    {
        using var f = new ProductFixture(); var product = f.Seed(); f.Category.IsActive = false;
        await f.Error(() => f.Update(), "validation_error", "The product category must be active."); f.Unchanged(product);
    }

    [Fact, Trait("CaseId", "PRODUCT-UPDATE-06"), Trait("Classification", "B")]
    public async Task Two_hundred_character_name_is_accepted()
    {
        using var f = new ProductFixture(); var product = f.Seed(); var name = new string('n', 200); f.Updated(await f.Update(UpdateInput() with { Name = name }), product, name: name);
    }

    [Fact, Trait("CaseId", "PRODUCT-UPDATE-07"), Trait("Classification", "B")]
    public async Task Two_hundred_and_one_character_name_is_rejected()
    {
        using var f = new ProductFixture(); var product = f.Seed(); await f.Error(() => f.Update(UpdateInput() with { Name = new string('n', 201) }), "validation_error", "Product name is required and cannot exceed 200 characters."); f.Unchanged(product);
    }

    [Fact, Trait("CaseId", "PRODUCT-UPDATE-08"), Trait("Classification", "B")]
    public async Task Fifty_character_unit_is_accepted_after_trimming()
    {
        using var f = new ProductFixture(); var product = f.Seed(); var unit = new string('u', 50); f.Updated(await f.Update(UpdateInput() with { Unit = " " + unit + " " }), product, unit: unit);
    }

    [Fact, Trait("CaseId", "PRODUCT-UPDATE-09"), Trait("Classification", "B")]
    public async Task Negative_near_date_threshold_is_rejected()
    {
        using var f = new ProductFixture(); var product = f.Seed(); await f.Error(() => f.Update(UpdateInput() with { NearDateThresholdHours = -1 }), "validation_error", "Near-date threshold must be non-negative and less than shelf life."); f.Unchanged(product);
    }

    [Fact, Trait("CaseId", "PRODUCT-UPDATE-10"), Trait("Classification", "B")]
    public async Task Threshold_equal_to_updated_shelf_life_is_rejected()
    {
        using var f = new ProductFixture(); var product = f.Seed(); await f.Error(() => f.Update(UpdateInput() with { NearDateThresholdHours = 72 }), "validation_error", "Near-date threshold must be non-negative and less than shelf life."); f.Unchanged(product);
    }

}

[Trait("ProductionMethod", "CatalogService.PublishProductAsync(Guid productId, CancellationToken cancellationToken)")]
public sealed class ProductPublishTests
{
    [Fact, Trait("CaseId", "PRODUCT-PUBLISH-01"), Trait("Classification", "N")]
    public async Task Draft_with_an_active_price_is_published_at_the_fixed_clock_time()
    {
        using var f = new ProductFixture(); var product = f.Seed(); f.Price(); f.Published(await f.Publish(), product);
    }

    [Fact, Trait("CaseId", "PRODUCT-PUBLISH-02"), Trait("Classification", "N")]
    public async Task Publishing_a_replacement_inactivates_a_published_predecessor()
    {
        using var f = new ProductFixture(); var product = f.Seed(); var predecessor = f.Seed("Published", OtherProductId, "SKU003"); product.ReplacesProductId = predecessor.Id; f.Price();
        f.Published(await f.Publish(), product); Assert.Equal("Inactive", predecessor.Status); Assert.Equal(Now, predecessor.InactivatedAt); Assert.Equal(Now, predecessor.UpdatedAt); Assert.Equal(Now.AddDays(-2), predecessor.PublishedAt);
    }

    [Fact, Trait("CaseId", "PRODUCT-PUBLISH-03"), Trait("Classification", "N")]
    public async Task Already_inactive_predecessor_keeps_its_original_inactivation_timestamp()
    {
        using var f = new ProductFixture(); var product = f.Seed(); var predecessor = f.Seed("Inactive", OtherProductId, "SKU003"); product.ReplacesProductId = predecessor.Id; f.Price();
        f.Published(await f.Publish(), product); Assert.Equal("Inactive", predecessor.Status); Assert.Equal(Now.AddDays(-1), predecessor.InactivatedAt); Assert.Equal(Now.AddDays(-1), predecessor.UpdatedAt);
    }

    [Fact, Trait("CaseId", "PRODUCT-PUBLISH-04"), Trait("Classification", "A")]
    public async Task Unknown_product_cannot_be_published()
    {
        using var f = new ProductFixture(); await f.Error(() => f.Publish(), "not_found", "Product was not found.");
    }

    [Fact, Trait("CaseId", "PRODUCT-PUBLISH-05"), Trait("Classification", "A")]
    public async Task Already_published_product_cannot_be_published_again()
    {
        using var f = new ProductFixture(); var product = f.Seed("Published"); await f.Error(() => f.Publish(), "invalid_transition", "Only Draft products can be published."); f.Unchanged(product, "Published");
    }

    [Fact, Trait("CaseId", "PRODUCT-PUBLISH-06"), Trait("Classification", "A")]
    public async Task Inactive_product_cannot_be_published()
    {
        using var f = new ProductFixture(); var product = f.Seed("Inactive"); await f.Error(() => f.Publish(), "invalid_transition", "Only Draft products can be published."); f.Unchanged(product, "Inactive");
    }

    [Fact, Trait("CaseId", "PRODUCT-PUBLISH-07"), Trait("Classification", "A")]
    public async Task Inactive_category_prevents_publishing_even_with_a_price()
    {
        using var f = new ProductFixture(); var product = f.Seed(); f.Price(); f.Category.IsActive = false;
        await f.Error(() => f.Publish(), "validation_error", "The product category must be active."); f.Unchanged(product);
    }

    [Fact, Trait("CaseId", "PRODUCT-PUBLISH-08"), Trait("Classification", "A")]
    public async Task Read_failure_does_not_attempt_to_save()
    {
        using var f = new ProductFixture(); var error = new IOException("read failed"); f.Store.ReadFailure = error;
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.Publish())); f.NoWrites();
    }

    [Fact, Trait("CaseId", "PRODUCT-PUBLISH-09"), Trait("Classification", "A")]
    public async Task Save_failure_propagates_after_the_in_memory_publication_transition()
    {
        using var f = new ProductFixture(); var product = f.Seed(); f.Price(); var error = new IOException("save failed"); f.Store.SaveFailure = error;
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.Publish())); Assert.Equal("Published", product.Status); Assert.Equal(Now, product.PublishedAt); Assert.Equal(Now, product.UpdatedAt); Assert.Equal(1, f.Store.Saves); f.Tokens();
    }

    [Fact, Trait("CaseId", "PRODUCT-PUBLISH-10"), Trait("Classification", "B")]
    public async Task Zero_active_prices_prevents_publication()
    {
        using var f = new ProductFixture(); var product = f.Seed();
        await f.Error(() => f.Publish(), "invalid_transition", "A product requires an active price before publishing."); f.Unchanged(product); Assert.Empty(f.Store.Prices);
    }

}

[Trait("ProductionMethod", "CatalogService.SetPriceAsync(Guid productId, decimal unitPrice, CancellationToken cancellationToken)")]
public sealed class ProductPriceTests
{
    [Fact, Trait("CaseId", "PRODUCT-PRICE-01"), Trait("Classification", "N")]
    public async Task New_draft_price_closes_the_previous_active_price_at_the_same_instant()
    {
        using var f = new ProductFixture(); var product = f.Seed(); var old = f.Price(); var result = await f.SetPrice(125m); f.PriceResult(result, 125m);
        Assert.False(old.IsActive); Assert.Equal(Now, old.EffectiveTo); Assert.Equal(100m, old.UnitPrice); Assert.Equal(Now.AddDays(-2), old.EffectiveFrom); f.Unchanged(product);
    }

    [Fact, Trait("CaseId", "PRODUCT-PRICE-02"), Trait("Classification", "N")]
    public async Task Published_product_accepts_a_replacement_price_without_changing_master_fields()
    {
        using var f = new ProductFixture(); var product = f.Seed("Published"); var old = f.Price(); f.PriceResult(await f.SetPrice(125m), 125m);
        Assert.False(old.IsActive); Assert.Equal(Now, old.EffectiveTo); Assert.Equal(2, f.Store.Prices.Count); f.Unchanged(product, "Published");
    }

    [Fact, Trait("CaseId", "PRODUCT-PRICE-03"), Trait("Classification", "A")]
    public async Task Inactive_product_cannot_receive_a_new_price()
    {
        using var f = new ProductFixture(); var product = f.Seed("Inactive"); await f.Error(() => f.SetPrice(125m), "invalid_transition", "Inactive products cannot receive new prices."); f.Unchanged(product, "Inactive");
    }

    [Fact, Trait("CaseId", "PRODUCT-PRICE-04"), Trait("Classification", "A")]
    public async Task Existing_active_price_cannot_be_added_again()
    {
        using var f = new ProductFixture(); f.Seed(); var old = f.Price(); await f.Error(() => f.SetPrice(100m), "conflict", "The supplied price is already active."); Assert.True(old.IsActive); Assert.Null(old.EffectiveTo);
    }

    [Fact, Trait("CaseId", "PRODUCT-PRICE-05"), Trait("Classification", "A")]
    public async Task Unknown_product_returns_not_found()
    {
        using var f = new ProductFixture(); await f.Error(() => f.SetPrice(125m), "not_found", "Product was not found.");
    }

    [Fact, Trait("CaseId", "PRODUCT-PRICE-06"), Trait("Classification", "B")]
    public async Task Zero_price_is_rejected_before_active_price_lookup()
    {
        using var f = new ProductFixture(); f.Seed(); await f.Error(() => f.SetPrice(0m), "validation_error", "Unit price must be greater than zero."); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "FindActivePriceAsync");
    }

    [Fact, Trait("CaseId", "PRODUCT-PRICE-07"), Trait("Classification", "B")]
    public async Task One_cent_price_is_preserved_exactly()
    {
        using var f = new ProductFixture(); f.Seed(); f.PriceResult(await f.SetPrice(0.01m), 0.01m);
    }

    [Fact, Trait("CaseId", "PRODUCT-PRICE-08"), Trait("Classification", "B")]
    public async Task Maximum_price_is_preserved_exactly()
    {
        using var f = new ProductFixture(); f.Seed(); f.PriceResult(await f.SetPrice(9_999_999_999_999_999.99m), 9_999_999_999_999_999.99m);
    }

    [Fact, Trait("CaseId", "PRODUCT-PRICE-09"), Trait("Classification", "B")]
    public async Task One_cent_above_maximum_price_is_rejected()
    {
        using var f = new ProductFixture(); f.Seed(); await f.Error(() => f.SetPrice(10_000_000_000_000_000m), "validation_error", "Unit price cannot exceed 9,999,999,999,999,999.99 and must use at most two decimal places.");
    }

    [Fact, Trait("CaseId", "PRODUCT-PRICE-10"), Trait("Classification", "B")]
    public async Task Fractional_cent_price_is_rejected_without_rounding()
    {
        using var f = new ProductFixture(); f.Seed(); await f.Error(() => f.SetPrice(0.001m), "validation_error", "Unit price cannot exceed 9,999,999,999,999,999.99 and must use at most two decimal places.");
    }

}

[Trait("ProductionMethod", "CatalogService.CloneProductAsync(Guid productId, CloneProductData data, CancellationToken cancellationToken)")]
public sealed class ProductCloneTests
{
    [Fact, Trait("CaseId", "PRODUCT-CLONE-01"), Trait("Classification", "N")]
    public async Task Clone_copies_allowed_master_fields_and_price_but_clears_lineage_and_publication()
    {
        using var f = new ProductFixture(); var source = f.Seed("Published"); f.Seed("Inactive", OtherProductId, "SKU003"); source.ReplacesProductId = OtherProductId; f.Price();
        f.Created(await f.Clone(), price: 100m, name: "Original product", unit: "Carton", shelf: 240, near: 24); f.Unchanged(source, "Published");
        Assert.Equal(OtherProductId, source.ReplacesProductId); Assert.Equal(Now.AddDays(-2), source.PublishedAt);
    }

    [Fact, Trait("CaseId", "PRODUCT-CLONE-02"), Trait("Classification", "N")]
    public async Task Explicit_clone_overrides_take_precedence_over_source_fields_and_price()
    {
        using var f = new ProductFixture(); var source = f.Seed("Published"); f.Price(); f.Store.Rows.Add(new() { Id = ParentId, Code = "CAT-10", Name = "Target", IsActive = true });
        var data = new CloneProductData("sku002", ParentId, "  New product  ", "  Box  ", 120, 12, 125m);
        f.Created(await f.Clone(data), categoryId: ParentId); f.Unchanged(source, "Published");
        Assert.DoesNotContain(f.Store.Calls, c => c.Method == "FindActivePriceAsync");
    }

    [Fact, Trait("CaseId", "PRODUCT-CLONE-03"), Trait("Classification", "N")]
    public async Task Inactive_source_can_be_cloned_to_an_independent_draft()
    {
        using var f = new ProductFixture(); var source = f.Seed("Inactive"); f.Price();
        f.Created(await f.Clone(), price: 100m, name: "Original product", unit: "Carton", shelf: 240, near: 24); f.Unchanged(source, "Inactive");
    }

    [Fact, Trait("CaseId", "PRODUCT-CLONE-04"), Trait("Classification", "N")]
    public async Task Source_without_price_creates_a_clone_without_synthesizing_a_price()
    {
        using var f = new ProductFixture(); var source = f.Seed();
        f.Created(await f.Clone(), price: null, name: "Original product", unit: "Carton", shelf: 240, near: 24); f.Unchanged(source);
    }

    [Fact, Trait("CaseId", "PRODUCT-CLONE-05"), Trait("Classification", "A")]
    public async Task Existing_target_SKU_prevents_clone_creation()
    {
        using var f = new ProductFixture(); f.Seed(); f.Seed(id: OtherProductId, sku: "SKU002"); await f.Error(() => f.Clone(), "conflict", "SKU 'SKU002' already exists."); Assert.Equal(2, f.Store.Products.Count);
    }

    [Fact, Trait("CaseId", "PRODUCT-CLONE-06"), Trait("Classification", "A")]
    public async Task Inactive_target_category_prevents_clone_creation()
    {
        using var f = new ProductFixture(); var source = f.Seed(); f.Category.IsActive = false;
        await f.Error(() => f.Clone(), "validation_error", "The product category must be active."); f.Unchanged(source);
    }

    [Fact, Trait("CaseId", "PRODUCT-CLONE-07"), Trait("Classification", "A")]
    public async Task Unknown_source_returns_not_found()
    {
        using var f = new ProductFixture(); await f.Error(() => f.Clone(), "not_found", "Product was not found.");
    }

    [Fact, Trait("CaseId", "PRODUCT-CLONE-08"), Trait("Classification", "B")]
    public async Task One_hour_shelf_life_with_zero_near_date_threshold_is_valid()
    {
        using var f = new ProductFixture(); var source = f.Seed(); var data = CloneInput() with { ShelfLifeHours = 1, NearDateThresholdHours = 0 };
        f.Created(await f.Clone(data), price: null, name: "Original product", unit: "Carton", shelf: 1, near: 0); f.Unchanged(source);
    }

    [Fact, Trait("CaseId", "PRODUCT-CLONE-09"), Trait("Classification", "B")]
    public async Task Clone_threshold_equal_to_shelf_life_is_rejected()
    {
        using var f = new ProductFixture(); f.Seed(); await f.Error(() => f.Clone(CloneInput() with { NearDateThresholdHours = 240 }), "validation_error", "Near-date threshold must be non-negative and less than shelf life.");
    }

    [Fact, Trait("CaseId", "PRODUCT-CLONE-10"), Trait("Classification", "B")]
    public async Task Explicit_zero_price_is_rejected_instead_of_falling_back_to_source_price()
    {
        using var f = new ProductFixture(); f.Seed(); var old = f.Price(); await f.Error(() => f.Clone(CloneInput() with { InitialUnitPrice = 0m }), "validation_error", "Unit price must be greater than zero."); Assert.True(old.IsActive); Assert.Null(old.EffectiveTo);
    }

}

[Trait("ProductionMethod", "CatalogService.CreateReplacementAsync(Guid productId, CreateReplacementProductData data, CancellationToken cancellationToken)")]
public sealed class ProductReplacementTests
{
    [Fact, Trait("CaseId", "PRODUCT-REPLACEMENT-01"), Trait("Classification", "N")]
    public async Task Replacement_inherits_active_price_and_links_to_published_predecessor()
    {
        using var f = new ProductFixture(); var source = f.Seed("Published"); f.Price();
        f.Created(await f.Replacement(), price: 100m, replaces: ProductId); f.Unchanged(source, "Published");
    }

    [Fact, Trait("CaseId", "PRODUCT-REPLACEMENT-02"), Trait("Classification", "N")]
    public async Task Explicit_price_overrides_predecessor_price_without_changing_the_original()
    {
        using var f = new ProductFixture(); var source = f.Seed("Published"); var old = f.Price();
        f.Created(await f.Replacement(ReplacementInput() with { InitialUnitPrice = 125m }), replaces: ProductId); f.Unchanged(source, "Published");
        Assert.True(old.IsActive); Assert.Equal(100m, old.UnitPrice); Assert.Null(old.EffectiveTo); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "FindActivePriceAsync");
    }

    [Fact, Trait("CaseId", "PRODUCT-REPLACEMENT-03"), Trait("Classification", "N")]
    public async Task Replacement_retains_an_inactive_predecessor_category_without_an_added_category_guard()
    {
        // DeleteCategory can inactivate a category referenced by a Published product. Replacement does not revalidate that category.
        using var f = new ProductFixture(); var source = f.Seed("Published"); f.Price(); f.Category.IsActive = false;
        f.Created(await f.Replacement(), price: 100m, replaces: ProductId); f.Unchanged(source, "Published");
        Assert.DoesNotContain(f.Store.Calls, c => c.Method == "FindCategoryAsync"); Assert.False(f.Category.IsActive);
    }

    [Fact, Trait("CaseId", "PRODUCT-REPLACEMENT-04"), Trait("Classification", "A")]
    public async Task Missing_predecessor_returns_not_found()
    {
        using var f = new ProductFixture(); await f.Error(() => f.Replacement(), "not_found", "Product was not found.");
    }

    [Fact, Trait("CaseId", "PRODUCT-REPLACEMENT-05"), Trait("Classification", "A")]
    public async Task Draft_predecessor_cannot_have_a_replacement_created()
    {
        using var f = new ProductFixture(); var source = f.Seed(); await f.Error(() => f.Replacement(), "invalid_transition", "A replacement SKU can only be created for a Published product."); f.Unchanged(source);
    }

    [Fact, Trait("CaseId", "PRODUCT-REPLACEMENT-06"), Trait("Classification", "A")]
    public async Task Existing_replacement_lineage_prevents_a_second_replacement()
    {
        using var f = new ProductFixture(); f.Seed("Published"); var existing = f.Seed(id: OtherProductId, sku: "SKU003"); existing.ReplacesProductId = ProductId;
        await f.Error(() => f.Replacement(), "conflict", "A replacement SKU already exists for this product."); Assert.Equal(2, f.Store.Products.Count);
    }

    [Fact, Trait("CaseId", "PRODUCT-REPLACEMENT-07"), Trait("Classification", "A")]
    public async Task Duplicate_replacement_SKU_is_rejected_before_lineage_lookup()
    {
        using var f = new ProductFixture(); f.Seed("Published"); f.Seed(id: OtherProductId, sku: "SKU002");
        await f.Error(() => f.Replacement(), "conflict", "SKU 'SKU002' already exists."); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "FindReplacementAsync");
    }

    [Fact, Trait("CaseId", "PRODUCT-REPLACEMENT-08"), Trait("Classification", "B")]
    public async Task Minimum_shelf_life_and_zero_threshold_are_accepted_for_replacement()
    {
        using var f = new ProductFixture(); f.Seed("Published"); f.Price();
        f.Created(await f.Replacement(ReplacementInput() with { ShelfLifeHours = 1, NearDateThresholdHours = 0 }), price: 100m, replaces: ProductId, shelf: 1, near: 0);
    }

    [Fact, Trait("CaseId", "PRODUCT-REPLACEMENT-09"), Trait("Classification", "B")]
    public async Task Threshold_equal_to_replacement_shelf_life_is_rejected()
    {
        using var f = new ProductFixture(); f.Seed("Published"); await f.Error(() => f.Replacement(ReplacementInput() with { NearDateThresholdHours = 120 }), "validation_error", "Near-date threshold must be non-negative and less than shelf life.");
    }

    [Fact, Trait("CaseId", "PRODUCT-REPLACEMENT-10"), Trait("Classification", "B")]
    public async Task Zero_initial_price_is_rejected_without_falling_back_to_predecessor()
    {
        using var f = new ProductFixture(); f.Seed("Published"); var old = f.Price();
        await f.Error(() => f.Replacement(ReplacementInput() with { InitialUnitPrice = 0m }), "validation_error", "Unit price must be greater than zero."); Assert.True(old.IsActive); Assert.Null(old.EffectiveTo);
    }

}

[Trait("ProductionMethod", "CatalogService.DeleteDraftProductAsync(Guid productId, CancellationToken cancellationToken)")]
public sealed class ProductDeleteTests
{
    [Fact, Trait("CaseId", "PRODUCT-DELETE-01"), Trait("Classification", "N")]
    public async Task Draft_deletion_removes_all_of_its_price_history_before_the_product()
    {
        using var f = new ProductFixture(); var product = f.Seed(); var prices = f.History(new[] { 80m, 100m });
        await f.Delete(); Assert.Equal(prices.Select(p => p.Id).Order(), f.Store.RemovedPrices.Select(p => p.Id).Order()); Assert.Same(product, Assert.Single(f.Store.RemovedProducts));
        Assert.Empty(f.Store.Products); Assert.Empty(f.Store.Prices); Assert.Equal(new[] { "RemovePrices", "RemoveProduct" }, f.Store.Mutations.Select(m => m.Method)); Assert.Equal(1, f.Store.Saves); f.Tokens();
    }

    [Fact, Trait("CaseId", "PRODUCT-DELETE-02"), Trait("Classification", "N")]
    public async Task Deleting_one_draft_preserves_another_product_and_its_prices()
    {
        using var f = new ProductFixture(); var product = f.Seed(); var removed = f.Price(); var other = f.Seed("Published", OtherProductId, "SKU003"); var retained = f.Price(OtherProductId);
        await f.Delete(); Assert.Same(product, Assert.Single(f.Store.RemovedProducts)); Assert.Same(removed, Assert.Single(f.Store.RemovedPrices));
        Assert.Same(other, Assert.Single(f.Store.Products)); Assert.Same(retained, Assert.Single(f.Store.Prices)); Assert.Equal(1, f.Store.Saves); f.Tokens();
    }

    [Fact, Trait("CaseId", "PRODUCT-DELETE-03"), Trait("Classification", "A")]
    public async Task Unknown_draft_returns_not_found()
    {
        using var f = new ProductFixture(); await f.Error(() => f.Delete(), "not_found", "Product was not found.");
    }

    [Fact, Trait("CaseId", "PRODUCT-DELETE-04"), Trait("Classification", "A")]
    public async Task Published_product_cannot_be_deleted()
    {
        using var f = new ProductFixture(); var product = f.Seed("Published"); await f.Error(() => f.Delete(), "invalid_transition", "Only Draft products can be deleted."); f.Unchanged(product, "Published");
    }

    [Fact, Trait("CaseId", "PRODUCT-DELETE-05"), Trait("Classification", "A")]
    public async Task Inactive_product_cannot_be_deleted()
    {
        using var f = new ProductFixture(); var product = f.Seed("Inactive"); await f.Error(() => f.Delete(), "invalid_transition", "Only Draft products can be deleted."); f.Unchanged(product, "Inactive");
    }

    [Fact, Trait("CaseId", "PRODUCT-DELETE-06"), Trait("Classification", "A")]
    public async Task Recorded_transaction_history_blocks_deletion_before_price_loading()
    {
        using var f = new ProductFixture(); var product = f.Seed(); f.Store.ProductsWithHistory.Add(ProductId);
        await f.Error(() => f.Delete(), "conflict", "A product with transaction history cannot be deleted."); f.Unchanged(product); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "ListPricesAsync");
    }

    [Fact, Trait("CaseId", "PRODUCT-DELETE-07"), Trait("Classification", "A")]
    public async Task Price_read_failure_prevents_removal_and_save()
    {
        using var f = new ProductFixture(); var product = f.Seed(); var error = new IOException("history failed"); f.Store.PriceReadFailure = error;
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.Delete())); f.NoWrites(); f.Unchanged(product); Assert.Contains(product, f.Store.Products);
    }

    [Fact, Trait("CaseId", "PRODUCT-DELETE-08"), Trait("Classification", "A")]
    public async Task Save_failure_propagates_after_removal_requests_without_asserting_database_rollback()
    {
        using var f = new ProductFixture(); var product = f.Seed(); var price = f.Price(); var error = new IOException("save failed"); f.Store.SaveFailure = error;
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.Delete())); Assert.Same(product, Assert.Single(f.Store.RemovedProducts)); Assert.Same(price, Assert.Single(f.Store.RemovedPrices)); Assert.Equal(1, f.Store.Saves); f.Tokens();
    }

    [Fact, Trait("CaseId", "PRODUCT-DELETE-09"), Trait("Classification", "B")]
    public async Task Zero_price_rows_still_allows_an_unused_draft_to_be_deleted()
    {
        using var f = new ProductFixture(); var product = f.Seed(); await f.Delete(); Assert.Empty(f.Store.RemovedPrices);
        Assert.Same(product, Assert.Single(f.Store.RemovedProducts)); Assert.Empty(f.Store.Products); Assert.Equal(1, f.Store.Saves); f.Tokens();
    }

    [Fact, Trait("CaseId", "PRODUCT-DELETE-10"), Trait("Classification", "B")]
    public async Task One_price_row_is_removed_without_requesting_blob_cleanup()
    {
        // Current implementation deletes prices and the product; it does not call image storage cleanup.
        using var f = new ProductFixture(); var product = f.Seed(); product.ImageBlobKey = "product/old.png"; var price = f.Price();
        await f.Delete(); Assert.Same(price, Assert.Single(f.Store.RemovedPrices)); Assert.Same(product, Assert.Single(f.Store.RemovedProducts)); Assert.Equal("product/old.png", product.ImageBlobKey); Assert.Equal(1, f.Store.Saves); f.Tokens();
    }

}

[Trait("ProductionMethod", "CatalogService.GetPriceSuggestionAsync(Guid productId, CancellationToken cancellationToken)")]
public sealed class ProductSuggestionTests
{
    [Fact, Trait("CaseId", "PRODUCT-SUGGESTION-01"), Trait("Classification", "N")]
    public async Task Unsorted_price_rows_are_ordered_by_effective_date_before_statistics()
    {
        using var f = new ProductFixture(); f.Seed(); f.History(new[] { 80m, 120m, 100m }); f.Store.Prices.Reverse();
        f.Suggested(await f.Suggestion(), ProductId, 100m, 100m, 80m, 120m, 3);
        Assert.Equal(ProductId, f.Store.Calls.Single(c => c.Method == "ListPricesAsync").Argument);
    }

    [Fact, Trait("CaseId", "PRODUCT-SUGGESTION-02"), Trait("Classification", "N")]
    public async Task Replacement_without_own_prices_uses_the_predecessor_history()
    {
        using var f = new ProductFixture(); var product = f.Seed(); f.Seed("Published", OtherProductId, "SKU003"); product.ReplacesProductId = OtherProductId; f.History(new[] { 10m, 30m }, OtherProductId);
        f.Suggested(await f.Suggestion(), OtherProductId, 30m, 20m, 10m, 30m, 2);
        Assert.Equal(new[] { ProductId, OtherProductId }, f.Store.Calls.Where(c => c.Method == "ListPricesAsync").Select(c => (Guid)c.Argument!));
    }

    [Fact, Trait("CaseId", "PRODUCT-SUGGESTION-03"), Trait("Classification", "N")]
    public async Task Own_history_takes_precedence_over_predecessor_prices()
    {
        using var f = new ProductFixture(); var product = f.Seed(); f.Seed("Published", OtherProductId, "SKU003"); product.ReplacesProductId = OtherProductId;
        f.History(new[] { 70m }); f.History(new[] { 1000m }, OtherProductId); f.Suggested(await f.Suggestion(), ProductId, 70m, 70m, 70m, 70m, 1);
        Assert.Equal(ProductId, f.Store.Calls.Single(c => c.Method == "ListPricesAsync").Argument);
    }

    [Fact, Trait("CaseId", "PRODUCT-SUGGESTION-04"), Trait("Classification", "A")]
    public async Task Missing_product_returns_not_found_before_history_loading()
    {
        using var f = new ProductFixture(); await f.Error(() => f.Suggestion(), "not_found", "Product was not found."); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "ListPricesAsync");
    }

    [Fact, Trait("CaseId", "PRODUCT-SUGGESTION-05"), Trait("Classification", "A")]
    public async Task No_own_or_predecessor_history_returns_not_found()
    {
        using var f = new ProductFixture(); f.Seed(); await f.Error(() => f.Suggestion(), "not_found", "No price history is available for this product.");
    }

    [Fact, Trait("CaseId", "PRODUCT-SUGGESTION-06"), Trait("Classification", "A")]
    public async Task History_dependency_failure_is_propagated_without_writes()
    {
        using var f = new ProductFixture(); f.Seed(); var error = new IOException("history failed"); f.Store.PriceReadFailure = error;
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.Suggestion())); f.NoWrites();
    }

    [Fact, Trait("CaseId", "PRODUCT-SUGGESTION-07"), Trait("Classification", "B")]
    public async Task One_sample_supplies_all_price_statistics()
    {
        using var f = new ProductFixture(); f.Seed(); f.History(new[] { 125m }); f.Suggested(await f.Suggestion(), ProductId, 125m, 125m, 125m, 125m, 1);
    }

    [Fact, Trait("CaseId", "PRODUCT-SUGGESTION-08"), Trait("Classification", "B")]
    public async Task Exactly_five_recent_rows_are_all_included()
    {
        using var f = new ProductFixture(); f.Seed(); f.History(new[] { 10m, 20m, 30m, 40m, 50m }); f.Suggested(await f.Suggestion(), ProductId, 50m, 30m, 10m, 50m, 5);
    }

    [Fact, Trait("CaseId", "PRODUCT-SUGGESTION-09"), Trait("Classification", "B")]
    public async Task Sixth_oldest_outlier_is_excluded_from_the_five_sample_window()
    {
        using var f = new ProductFixture(); f.Seed(); f.History(new[] { 999m, 10m, 20m, 30m, 40m, 50m }); f.Suggested(await f.Suggestion(), ProductId, 50m, 30m, 10m, 50m, 5);
    }

    [Fact, Trait("CaseId", "PRODUCT-SUGGESTION-10"), Trait("Classification", "B")]
    public async Task Half_cent_average_uses_the_current_default_midpoint_to_even_rounding()
    {
        // (10.00 + 10.01) / 2 = 10.005; decimal.Round(..., 2) uses ToEven, giving 10.00.
        using var f = new ProductFixture(); f.Seed(); f.History(new[] { 10m, 10.01m }); f.Suggested(await f.Suggestion(), ProductId, 10.01m, 10m, 10m, 10.01m, 2);
    }

}
