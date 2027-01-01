using FSCM.Application.Features.Catalog;
using static FSCM.UnitTests.Catalog.CategoryFixture;

namespace FSCM.UnitTests.Catalog;

[Trait("ProductionMethod", "CatalogService.CreateCategoryAsync(Guid? parentCategoryId, string? code, string name, string? description, CancellationToken cancellationToken)")]
public sealed class CategoryCreateTests
{
    [Fact, Trait("CaseId", "CATEGORY-CREATE-01"), Trait("Classification", "N")]
    public async Task Explicit_code_name_and_description_are_normalized_with_an_active_parent()
    {
        using var f = new CategoryFixture(); f.Seed(ParentId, code: "CAT-10", name: "Parent");
        f.Created(await f.Create(parent: ParentId, code: "  cat-02  "), parent: ParentId);
        Assert.DoesNotContain(f.Store.Calls, c => c.Method == "NextCategoryCodeAsync");
    }

    [Fact, Trait("CaseId", "CATEGORY-CREATE-02"), Trait("Classification", "N")]
    public async Task Auto_generation_retries_a_colliding_code_before_adding_the_category()
    {
        using var f = new CategoryFixture(); f.Seed(code: "CAT-02"); f.Store.NextCodes.Enqueue("CAT-03");
        f.Created(await f.Create(code: null), code: "CAT-03"); Assert.Equal(2, f.Store.Calls.Count(c => c.Method == "NextCategoryCodeAsync"));
        Assert.Equal(new[] { "CAT-02", "CAT-03" }, f.Store.Calls.Where(c => c.Method == "FindCategoryByCodeAsync").Select(c => (string)c.Argument!));
    }

    [Fact, Trait("CaseId", "CATEGORY-CREATE-03"), Trait("Classification", "A")]
    public async Task Duplicate_explicit_code_is_rejected_before_name_lookup()
    {
        using var f = new CategoryFixture(); f.Seed(code: "CAT-02"); await f.Error(() => f.Create(), "conflict", "Category code 'CAT-02' already exists.");
        Assert.DoesNotContain(f.Store.Calls, c => c.Method == "FindCategoryByNameAsync");
    }

    [Fact, Trait("CaseId", "CATEGORY-CREATE-04"), Trait("Classification", "A")]
    public async Task Duplicate_trimmed_name_is_rejected()
    {
        using var f = new CategoryFixture(); f.Seed(name: "Dairy"); await f.Error(() => f.Create(), "conflict", "Category name 'Dairy' already exists.");
        Assert.Equal("Dairy", f.Store.Calls.Single(c => c.Method == "FindCategoryByNameAsync").Argument);
    }

    [Fact, Trait("CaseId", "CATEGORY-CREATE-05"), Trait("Classification", "A")]
    public async Task Inactive_parent_prevents_category_creation()
    {
        using var f = new CategoryFixture(); f.Seed(ParentId, active: false); await f.Error(() => f.Create(parent: ParentId), "validation_error", "The parent category must be active.");
    }

    [Fact, Trait("CaseId", "CATEGORY-CREATE-06"), Trait("Classification", "B")]
    public async Task One_hundred_and_fifty_trimmed_name_characters_are_accepted()
    {
        using var f = new CategoryFixture(); var name = new string('n', 150); f.Created(await f.Create(name: " " + name + " "), name: name);
    }

    [Fact, Trait("CaseId", "CATEGORY-CREATE-07"), Trait("Classification", "B")]
    public async Task One_hundred_and_fifty_one_name_characters_are_rejected_without_store_calls()
    {
        using var f = new CategoryFixture(); await f.Error(() => f.Create(name: new string('n', 151)), "validation_error", "Category name is required and cannot exceed 150 characters."); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "CATEGORY-CREATE-08"), Trait("Classification", "B")]
    public async Task Four_thousand_raw_description_characters_are_accepted()
    {
        using var f = new CategoryFixture(); var description = new string('d', 4000); f.Created(await f.Create(description: description), description: description);
    }

    [Fact, Trait("CaseId", "CATEGORY-CREATE-09"), Trait("Classification", "B")]
    public async Task Four_thousand_and_one_raw_description_characters_are_rejected_before_trimming()
    {
        using var f = new CategoryFixture(); await f.Error(() => f.Create(description: " " + new string('d', 3999) + " "), "validation_error", "Category description cannot exceed 4000 characters."); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "CATEGORY-CREATE-10"), Trait("Classification", "B")]
    public async Task Whitespace_name_is_rejected_before_allocating_a_code()
    {
        using var f = new CategoryFixture(); await f.Error(() => f.Create(code: null, name: "  "), "validation_error", "Category name is required and cannot exceed 150 characters."); Assert.Empty(f.Store.Calls);
    }

}

[Trait("ProductionMethod", "CatalogService.UpdateCategoryAsync(Guid categoryId, Guid? parentCategoryId, string name, string? description, CancellationToken cancellationToken)")]
public sealed class CategoryUpdateTests
{
    [Fact, Trait("CaseId", "CATEGORY-UPDATE-01"), Trait("Classification", "N")]
    public async Task Reparenting_traverses_active_ancestors_and_preserves_identity_and_MLOR()
    {
        using var f = new CategoryFixture(); var category = f.Seed(); f.Seed(ParentId, parent: GrandparentId, code: "CAT-10", name: "Parent"); f.Seed(GrandparentId, code: "CAT-11", name: "Root");
        f.Updated(await f.Update(parent: ParentId), category, parent: ParentId);
        Assert.Equal(new[] { CategoryId, ParentId, GrandparentId }, f.Store.Calls.Where(c => c.Method == "FindCategoryAsync").Select(c => (Guid)c.Argument!));
    }

    [Fact, Trait("CaseId", "CATEGORY-UPDATE-02"), Trait("Classification", "N")]
    public async Task Own_name_is_not_a_duplicate_and_existing_parent_can_be_removed()
    {
        using var f = new CategoryFixture(); var category = f.Seed(parent: ParentId); f.Seed(ParentId, code: "CAT-10", name: "Parent"); f.Updated(await f.Update(name: " Original "), category, name: "Original");
        Assert.Equal(1, f.Store.Calls.Count(c => c.Method == "FindCategoryAsync"));
    }

    [Fact, Trait("CaseId", "CATEGORY-UPDATE-03"), Trait("Classification", "A")]
    public async Task Another_category_with_the_requested_name_prevents_mutation()
    {
        using var f = new CategoryFixture(); var category = f.Seed(); f.Seed(ParentId, code: "CAT-10", name: "Revised");
        await f.Error(() => f.Update(), "conflict", "Category name 'Revised' already exists."); f.Unchanged(category);
    }

    [Fact, Trait("CaseId", "CATEGORY-UPDATE-04"), Trait("Classification", "A")]
    public async Task Category_cannot_be_its_own_parent()
    {
        using var f = new CategoryFixture(); var category = f.Seed(); await f.Error(() => f.Update(parent: CategoryId), "validation_error", "A category cannot be its own parent."); f.Unchanged(category);
    }

    [Fact, Trait("CaseId", "CATEGORY-UPDATE-05"), Trait("Classification", "A")]
    public async Task Descendant_parent_would_create_a_cycle()
    {
        using var f = new CategoryFixture(); var category = f.Seed(); f.Seed(ParentId, parent: CategoryId, code: "CAT-10", name: "Child");
        await f.Error(() => f.Update(parent: ParentId), "validation_error", "The category relationship would create a cycle."); f.Unchanged(category);
    }

    [Fact, Trait("CaseId", "CATEGORY-UPDATE-06"), Trait("Classification", "A")]
    public async Task Missing_parent_is_rejected_without_assignment()
    {
        using var f = new CategoryFixture(); var category = f.Seed(); await f.Error(() => f.Update(parent: ParentId), "not_found", "Category was not found."); f.Unchanged(category);
    }

    [Fact, Trait("CaseId", "CATEGORY-UPDATE-07"), Trait("Classification", "A")]
    public async Task Inactive_ancestor_above_an_active_parent_is_also_rejected()
    {
        using var f = new CategoryFixture(); var category = f.Seed(); f.Seed(ParentId, parent: GrandparentId, code: "CAT-10", name: "Parent"); f.Seed(GrandparentId, active: false, code: "CAT-11", name: "Root");
        await f.Error(() => f.Update(parent: ParentId), "validation_error", "The parent category must be active."); f.Unchanged(category);
    }

    [Fact, Trait("CaseId", "CATEGORY-UPDATE-08"), Trait("Classification", "B")]
    public async Task Maximum_length_name_is_accepted_after_trimming()
    {
        using var f = new CategoryFixture(); var category = f.Seed(); var name = new string('n', 150); f.Updated(await f.Update(name: " " + name + " "), category, name: name);
    }

    [Fact, Trait("CaseId", "CATEGORY-UPDATE-09"), Trait("Classification", "B")]
    public async Task Raw_description_above_four_thousand_is_rejected_before_optional_normalization()
    {
        using var f = new CategoryFixture(); var category = f.Seed(); await f.Error(() => f.Update(description: " " + new string('d', 3999) + " "), "validation_error", "Category description cannot exceed 4000 characters."); f.Unchanged(category);
    }

    [Fact, Trait("CaseId", "CATEGORY-UPDATE-10"), Trait("Classification", "B")]
    public async Task Single_character_name_and_blank_description_are_accepted()
    {
        using var f = new CategoryFixture(); var category = f.Seed(); f.Updated(await f.Update(name: " A ", description: "  "), category, name: "A", description: null);
    }

}

[Trait("ProductionMethod", "CatalogService.SetCategoryStatusAsync(Guid categoryId, bool isActive, CancellationToken cancellationToken)")]
public sealed class CategoryStatusTests
{
    [Fact, Trait("CaseId", "CATEGORY-STATUS-01"), Trait("Classification", "N")]
    public async Task Inactive_root_is_activated_and_timestamped()
    {
        using var f = new CategoryFixture(); var category = f.Seed(active: false); await f.Status(true);
        Assert.True(category.IsActive); Assert.Equal(Now, category.UpdatedAt); Assert.Equal("Original", category.Name); Assert.Equal(0.5m, category.DefaultMlorRatio); Assert.Equal(1, f.Store.Saves); f.Tokens();
    }

    [Fact, Trait("CaseId", "CATEGORY-STATUS-02"), Trait("Classification", "N")]
    public async Task Inactive_child_can_be_activated_with_an_active_parent()
    {
        using var f = new CategoryFixture(); var category = f.Seed(active: false, parent: ParentId); f.Seed(ParentId, code: "CAT-10", name: "Parent"); await f.Status(true);
        Assert.True(category.IsActive); Assert.Equal(ParentId, category.ParentCategoryId); Assert.Equal(Now, category.UpdatedAt); Assert.Equal(1, f.Store.Saves); f.Tokens();
    }

    [Fact, Trait("CaseId", "CATEGORY-STATUS-03"), Trait("Classification", "N")]
    public async Task Active_category_without_active_dependents_can_be_inactivated()
    {
        using var f = new CategoryFixture(); var category = f.Seed(); f.Seed(ParentId, parent: CategoryId, active: false, code: "CAT-10", name: "Child"); f.Store.AnyProducts.Add(CategoryId); await f.Status(false);
        Assert.False(category.IsActive); Assert.Equal(Now, category.UpdatedAt); Assert.Equal(1, f.Store.Saves); Assert.Empty(f.Store.Removed); f.Tokens();
    }

    [Fact, Trait("CaseId", "CATEGORY-STATUS-04"), Trait("Classification", "A")]
    public async Task Missing_category_returns_not_found()
    {
        using var f = new CategoryFixture(); await f.Error(() => f.Status(true), "not_found", "Category was not found.");
    }

    [Fact, Trait("CaseId", "CATEGORY-STATUS-05"), Trait("Classification", "A")]
    public async Task Inactive_parent_blocks_activation()
    {
        using var f = new CategoryFixture(); var category = f.Seed(active: false, parent: ParentId); f.Seed(ParentId, active: false, code: "CAT-10", name: "Parent");
        await f.Error(() => f.Status(true), "invalid_transition", "Activate the parent category first."); f.Unchanged(category, active: false, parent: ParentId);
    }

    [Fact, Trait("CaseId", "CATEGORY-STATUS-06"), Trait("Classification", "A")]
    public async Task Active_child_blocks_inactivation_before_product_lookup()
    {
        using var f = new CategoryFixture(); var category = f.Seed(); f.Seed(ParentId, parent: CategoryId, code: "CAT-10", name: "Child");
        await f.Error(() => f.Status(false), "invalid_transition", "A category with active child categories cannot be inactivated."); f.Unchanged(category);
        Assert.DoesNotContain(f.Store.Calls, c => c.Method == "CategoryHasActiveProductsAsync");
    }

    [Fact, Trait("CaseId", "CATEGORY-STATUS-07"), Trait("Classification", "A")]
    public async Task Draft_or_published_product_blocks_inactivation()
    {
        using var f = new CategoryFixture(); var category = f.Seed(); f.Store.ActiveProducts.Add(CategoryId);
        await f.Error(() => f.Status(false), "invalid_transition", "A category with Draft or Published products cannot be inactivated."); f.Unchanged(category);
    }

    [Fact, Trait("CaseId", "CATEGORY-STATUS-08"), Trait("Classification", "A")]
    public async Task Save_failure_is_propagated_after_in_memory_transition()
    {
        using var f = new CategoryFixture(); var category = f.Seed(); var error = new IOException("save failed"); f.Store.SaveFailure = error;
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.Status(false))); Assert.False(category.IsActive); Assert.Equal(Now, category.UpdatedAt); Assert.Equal(1, f.Store.Saves); f.Tokens();
    }

    [Fact, Trait("CaseId", "CATEGORY-STATUS-09"), Trait("Classification", "B")]
    public async Task Requesting_current_active_state_returns_before_dependent_queries()
    {
        using var f = new CategoryFixture(); var category = f.Seed(); f.Store.ActiveProducts.Add(CategoryId); await f.Status(true);
        f.Unchanged(category); f.NoWrites(); Assert.Equal("FindCategoryAsync", Assert.Single(f.Store.Calls).Method);
    }

    [Fact, Trait("CaseId", "CATEGORY-STATUS-10"), Trait("Classification", "B")]
    public async Task Requesting_current_inactive_state_does_not_validate_its_parent()
    {
        using var f = new CategoryFixture(); var category = f.Seed(active: false, parent: ParentId); f.Seed(ParentId, active: false, code: "CAT-10", name: "Parent"); await f.Status(false);
        f.Unchanged(category, active: false, parent: ParentId); f.NoWrites(); Assert.Single(f.Store.Calls);
    }

}

[Trait("ProductionMethod", "CatalogService.DeleteCategoryAsync(Guid categoryId, CancellationToken cancellationToken)")]
public sealed class CategoryDeleteTests
{
    [Fact, Trait("CaseId", "CATEGORY-DELETE-01"), Trait("Classification", "N")]
    public async Task Category_referenced_by_an_active_product_is_inactivated_and_retained()
    {
        using var f = new CategoryFixture(); var category = f.Seed(); f.Store.ActiveProducts.Add(CategoryId); var result = await f.Delete();
        Assert.Equal(new DeleteCategoryResult(CategoryId, false, true), result); Assert.False(category.IsActive); Assert.Equal(Now, category.UpdatedAt);
        Assert.Contains(category, f.Store.Rows); Assert.Empty(f.Store.Removed); Assert.Equal(1, f.Store.Saves); f.Tokens();
    }

    [Fact, Trait("CaseId", "CATEGORY-DELETE-02"), Trait("Classification", "N")]
    public async Task Inactive_children_preserve_the_parent_record_and_allow_soft_deletion()
    {
        using var f = new CategoryFixture(); var category = f.Seed(); var child = f.Seed(ParentId, parent: CategoryId, active: false, code: "CAT-10", name: "Child");
        var result = await f.Delete(); Assert.Equal(new DeleteCategoryResult(CategoryId, false, true), result); Assert.False(category.IsActive); Assert.Equal(Now, category.UpdatedAt);
        Assert.Equal(CategoryId, child.ParentCategoryId); Assert.Equal(2, f.Store.Rows.Count); Assert.Empty(f.Store.Removed); Assert.Equal(1, f.Store.Saves); f.Tokens();
    }

    [Fact, Trait("CaseId", "CATEGORY-DELETE-03"), Trait("Classification", "N")]
    public async Task Already_inactive_referenced_category_returns_without_saving()
    {
        using var f = new CategoryFixture(); var category = f.Seed(active: false); f.Store.AnyProducts.Add(CategoryId);
        Assert.Equal(new DeleteCategoryResult(CategoryId, false, true), await f.Delete()); f.Unchanged(category, active: false); f.NoWrites(); Assert.Contains(category, f.Store.Rows);
    }

    [Fact, Trait("CaseId", "CATEGORY-DELETE-04"), Trait("Classification", "A")]
    public async Task Active_child_prevents_deletion_and_keeps_parent_active()
    {
        using var f = new CategoryFixture(); var category = f.Seed(); f.Seed(ParentId, parent: CategoryId, code: "CAT-10", name: "Child");
        await f.Error(() => f.Delete(), "invalid_transition", "A category with active child categories cannot be deleted; inactivate the children first."); f.Unchanged(category); Assert.Equal(2, f.Store.Rows.Count);
    }

    [Fact, Trait("CaseId", "CATEGORY-DELETE-05"), Trait("Classification", "A")]
    public async Task Missing_category_returns_not_found_without_dependency_queries()
    {
        using var f = new CategoryFixture(); await f.Error(() => f.Delete(), "not_found", "Category was not found."); Assert.Equal("FindCategoryAsync", Assert.Single(f.Store.Calls).Method);
    }

    [Fact, Trait("CaseId", "CATEGORY-DELETE-06"), Trait("Classification", "A")]
    public async Task Read_failure_is_propagated_without_removing_any_category()
    {
        using var f = new CategoryFixture(); var category = f.Seed(); var error = new IOException("read failed"); f.Store.ReadFailure = error;
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.Delete())); f.Unchanged(category); f.NoWrites(); Assert.Contains(category, f.Store.Rows);
    }

    [Fact, Trait("CaseId", "CATEGORY-DELETE-07"), Trait("Classification", "A")]
    public async Task Hard_delete_save_failure_propagates_after_remove_was_requested()
    {
        using var f = new CategoryFixture(); var category = f.Seed(); var error = new IOException("save failed"); f.Store.SaveFailure = error;
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.Delete())); Assert.Same(category, Assert.Single(f.Store.Removed)); Assert.DoesNotContain(category, f.Store.Rows);
        Assert.Equal(1, f.Store.Saves); Assert.Empty(f.Store.Added); f.Tokens();
    }

    [Fact, Trait("CaseId", "CATEGORY-DELETE-08"), Trait("Classification", "B")]
    public async Task Zero_child_and_zero_product_references_allow_hard_deletion()
    {
        using var f = new CategoryFixture(); var category = f.Seed(); Assert.Equal(new DeleteCategoryResult(CategoryId, true, false), await f.Delete());
        Assert.Same(category, Assert.Single(f.Store.Removed)); Assert.Empty(f.Store.Rows); Assert.Equal(1, f.Store.Saves);
        Assert.DoesNotContain(f.Store.Calls, c => c.Method == "CategoryHasActiveChildrenAsync"); f.Tokens();
    }

    [Fact, Trait("CaseId", "CATEGORY-DELETE-09"), Trait("Classification", "B")]
    public async Task One_inactive_product_reference_is_enough_to_prevent_hard_deletion()
    {
        using var f = new CategoryFixture(); var category = f.Seed(); f.Store.AnyProducts.Add(CategoryId);
        Assert.Equal(new DeleteCategoryResult(CategoryId, false, true), await f.Delete()); Assert.Contains(category, f.Store.Rows); Assert.False(category.IsActive);
        Assert.Empty(f.Store.Removed); Assert.Equal(1, f.Store.Saves); Assert.Equal(Now, category.UpdatedAt); f.Tokens();
    }

    [Fact, Trait("CaseId", "CATEGORY-DELETE-10"), Trait("Classification", "B")]
    public async Task Unreferenced_inactive_category_is_still_hard_deleted()
    {
        using var f = new CategoryFixture(); var category = f.Seed(active: false);
        Assert.Equal(new DeleteCategoryResult(CategoryId, true, false), await f.Delete()); Assert.Same(category, Assert.Single(f.Store.Removed));
        Assert.Empty(f.Store.Rows); Assert.False(category.IsActive); Assert.Equal(Now.AddDays(-1), category.UpdatedAt); Assert.Equal(1, f.Store.Saves); f.Tokens();
    }

}
