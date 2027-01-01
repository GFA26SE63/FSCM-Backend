using FSCM.Application.Features.Catalog;
using FSCM.Application.Features.Retailers;
using FSCM.Application.Features.WarehouseConfiguration;
using static FSCM.UnitTests.Retailers.RetailerFixture;

namespace FSCM.UnitTests.Retailers;

[Trait("ProductionMethod", "RetailerService.SubmitForReviewAsync(Guid retailerId, Guid actorUserId, CancellationToken cancellationToken)")]
public sealed class RetailerSubmitForReviewTests
{
    [Fact, Trait("CaseId", "RETAILER-SUBMITFORREVIEW-01"), Trait("Classification", "N")]
    public async Task Draft_with_multiple_valid_MLOR_entries_enters_the_review_queue()
    {
        using var f = new RetailerFixture(RetailerStatuses.Draft); f.Mlor(product: ProductId); f.Submitted(await f.Submit()); Assert.Equal(2, f.Store.Mlors.Count);
    }

    [Fact, Trait("CaseId", "RETAILER-SUBMITFORREVIEW-02"), Trait("Classification", "N")]
    public async Task Rejected_declaration_resubmission_clears_the_previous_review_fields()
    {
        using var f = new RetailerFixture(RetailerStatuses.Rejected); f.Mlor(product: ProductId); f.Row.ReviewedAt = Now.AddDays(-2); f.Row.ReviewedByUserId = AccountId; f.Row.ReviewReason = "Old rejection"; f.Submitted(await f.Submit());
    }

    [Fact, Trait("CaseId", "RETAILER-SUBMITFORREVIEW-03"), Trait("Classification", "A")]
    public async Task Unknown_declaration_is_reported_before_reading_MLOR()
    {
        using var f = new RetailerFixture(RetailerStatuses.Draft); f.Store.Row = null; await f.Error(() => f.Submit(), "not_found", "Retailer was not found."); Assert.Single(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "RETAILER-SUBMITFORREVIEW-04"), Trait("Classification", "A")]
    public async Task Another_salesperson_cannot_submit_the_declaration()
    {
        using var f = new RetailerFixture(RetailerStatuses.Draft); f.Row.DeclaredByUserId = Guid.Parse("b1000000-0000-0000-0000-000000000010"); await f.Error(() => f.Submit(), "forbidden", "Only the declaring Sales user can submit this declaration."); Assert.Single(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "RETAILER-SUBMITFORREVIEW-05"), Trait("Classification", "A")]
    public async Task Already_pending_declaration_cannot_be_submitted_again()
    {
        using var f = new RetailerFixture(RetailerStatuses.PendingApproval); await f.Error(() => f.Submit(), "invalid_transition", "Only a draft or rejected declaration can be submitted."); Assert.Single(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "RETAILER-SUBMITFORREVIEW-06"), Trait("Classification", "A")]
    public async Task Active_retailer_cannot_reenter_review_through_submission()
    {
        using var f = new RetailerFixture(RetailerStatuses.Active); await f.Error(() => f.Submit(), "invalid_transition", "Only a draft or rejected declaration can be submitted."); Assert.Single(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "RETAILER-SUBMITFORREVIEW-07"), Trait("Classification", "A")]
    public async Task Declaration_lookup_failure_propagates_before_mutation()
    {
        using var f = new RetailerFixture(RetailerStatuses.Draft); var failure = new IOException("retailer provider failed"); f.Store.FailingMethod = "FindForUpdateAsync"; f.Store.Failure = failure; Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => f.Submit())); f.NoWrites(); Assert.Equal(RetailerStatuses.Draft, f.Row.Status);
    }

    [Fact, Trait("CaseId", "RETAILER-SUBMITFORREVIEW-08"), Trait("Classification", "A")]
    public async Task Save_failure_leaves_the_staged_pending_status_and_audit_visible()
    {
        using var f = new RetailerFixture(RetailerStatuses.Draft); var failure = new IOException("retailer provider failed"); f.Store.FailingMethod = "SaveChangesAsync"; f.Store.Failure = failure; Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => f.Submit())); Assert.Equal(RetailerStatuses.PendingApproval, f.Row.Status); Assert.Equal(Now, f.Row.UpdatedAt); Assert.Equal(1, f.Store.Saves); f.Audit("RetailerDeclarationSubmitted"); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "FindViewAsync"); f.Tokens();
    }

    [Fact, Trait("CaseId", "RETAILER-SUBMITFORREVIEW-09"), Trait("Classification", "B")]
    public async Task Zero_active_MLOR_entries_blocks_submission()
    {
        using var f = new RetailerFixture(RetailerStatuses.Draft); f.Store.Mlors.Clear(); await f.Error(() => f.Submit(), "validation_error", "A Retailer declaration requires at least one valid Category or SKU MLOR entry before review or activation."); Assert.Equal(RetailerStatuses.Draft, f.Row.Status);
    }

    [Fact, Trait("CaseId", "RETAILER-SUBMITFORREVIEW-10"), Trait("Classification", "B")]
    public async Task One_valid_MLOR_entry_meets_the_minimum_submission_requirement()
    {
        using var f = new RetailerFixture(RetailerStatuses.Draft); f.Submitted(await f.Submit()); Assert.Single(f.Store.Mlors);
    }

}

[Trait("ProductionMethod", "RetailerService.SetActiveAsync(Guid retailerId, bool isActive, Guid actorUserId, CancellationToken cancellationToken)")]
public sealed class RetailerSetActiveTests
{
    [Fact, Trait("CaseId", "RETAILER-SETACTIVE-01"), Trait("Classification", "N")]
    public async Task Inactivation_changes_retailer_status_without_deactivating_or_rewriting_its_account()
    {
        using var f = new RetailerFixture(RetailerStatuses.Active); f.StatusChanged(await f.Status(), false); Assert.Equal(1, f.Store.Calls.Count(c => c.Method == "ListMlorDeclarationsAsync"));
    }

    [Fact, Trait("CaseId", "RETAILER-SETACTIVE-02"), Trait("Classification", "N")]
    public async Task Reactivation_accepts_multiple_valid_MLOR_entries()
    {
        using var f = new RetailerFixture(RetailerStatuses.Inactive); f.Mlor(product: ProductId); f.StatusChanged(await f.Status(true), true); Assert.Equal(2, f.Store.Mlors.Count); Assert.Equal(2, f.Store.Calls.Count(c => c.Method == "ListMlorDeclarationsAsync"));
    }

    [Fact, Trait("CaseId", "RETAILER-SETACTIVE-03"), Trait("Classification", "A")]
    public async Task Missing_retailer_is_rejected_before_status_transition()
    {
        using var f = new RetailerFixture(RetailerStatuses.Draft); f.Store.Row = null; await f.Error(() => f.Status(), "not_found", "Retailer was not found.");
    }

    [Fact, Trait("CaseId", "RETAILER-SETACTIVE-04"), Trait("Classification", "A")]
    public async Task Already_active_retailer_is_not_an_idempotent_reactivation()
    {
        using var f = new RetailerFixture(RetailerStatuses.Active); await f.Error(() => f.Status(true), "invalid_transition", "Only an inactive Retailer can be reactivated.");
    }

    [Fact, Trait("CaseId", "RETAILER-SETACTIVE-05"), Trait("Classification", "A")]
    public async Task Already_inactive_retailer_is_not_an_idempotent_inactivation()
    {
        using var f = new RetailerFixture(RetailerStatuses.Inactive); await f.Error(() => f.Status(), "invalid_transition", "Only an active Retailer can be inactivated.");
    }

    [Fact, Trait("CaseId", "RETAILER-SETACTIVE-06"), Trait("Classification", "A")]
    public async Task Draft_declaration_cannot_be_inactivated()
    {
        using var f = new RetailerFixture(RetailerStatuses.Draft); await f.Error(() => f.Status(), "invalid_transition", "Only an active Retailer can be inactivated.");
    }

    [Fact, Trait("CaseId", "RETAILER-SETACTIVE-07"), Trait("Classification", "A")]
    public async Task Status_lookup_failure_is_preserved()
    {
        using var f = new RetailerFixture(RetailerStatuses.Active); var failure = new IOException("retailer provider failed"); f.Store.FailingMethod = "FindForUpdateAsync"; f.Store.Failure = failure; Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => f.Status())); f.NoWrites();
    }

    [Fact, Trait("CaseId", "RETAILER-SETACTIVE-08"), Trait("Classification", "A")]
    public async Task Save_failure_propagates_after_the_status_has_changed_in_memory()
    {
        using var f = new RetailerFixture(RetailerStatuses.Active); var failure = new IOException("retailer provider failed"); f.Store.FailingMethod = "SaveChangesAsync"; f.Store.Failure = failure; Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => f.Status())); Assert.Equal(RetailerStatuses.Inactive, f.Row.Status); Assert.Equal(Now, f.Row.UpdatedAt); f.Audit("RetailerInactivated"); Assert.Equal(1, f.Store.Saves); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "FindViewAsync"); f.Tokens();
    }

    [Fact, Trait("CaseId", "RETAILER-SETACTIVE-09"), Trait("Classification", "B")]
    public async Task Zero_active_MLOR_entries_prevents_reactivation()
    {
        using var f = new RetailerFixture(RetailerStatuses.Inactive); f.Store.Mlors.Clear(); await f.Error(() => f.Status(true), "validation_error", "A Retailer declaration requires at least one valid Category or SKU MLOR entry before review or activation."); Assert.Equal(RetailerStatuses.Inactive, f.Row.Status);
    }

    [Fact, Trait("CaseId", "RETAILER-SETACTIVE-10"), Trait("Classification", "B")]
    public async Task Exactly_one_valid_MLOR_entry_allows_reactivation()
    {
        using var f = new RetailerFixture(RetailerStatuses.Inactive); f.StatusChanged(await f.Status(true), true); Assert.Single(f.Store.Mlors);
    }

}

[Trait("ProductionMethod", "RetailerService.UpdateCreditTermsAsync(Guid retailerId, Guid actorUserId, int creditTermDays, decimal creditLimit, string? reason, CancellationToken cancellationToken)")]
public sealed class RetailerUpdateCreditTermsTests
{
    [Fact, Trait("CaseId", "RETAILER-UPDATECREDITTERMS-01"), Trait("Classification", "N")]
    public async Task Configured_credit_term_and_limit_are_updated_with_before_and_after_audit()
    {
        using var f = new RetailerFixture(RetailerStatuses.Active); f.CreditChanged(await f.Credit());
    }

    [Fact, Trait("CaseId", "RETAILER-UPDATECREDITTERMS-02"), Trait("Classification", "N")]
    public async Task Existing_disabled_term_can_be_retained_without_loading_the_current_options()
    {
        using var f = new RetailerFixture(RetailerStatuses.Active); f.Config(BusinessConfigurationKeys.DisabledCreditTermDays, "[7]"); f.CreditChanged(await f.Credit(days: 7), days: 7); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "FindCurrentConfigurationAsync");
    }

    [Fact, Trait("CaseId", "RETAILER-UPDATECREDITTERMS-03"), Trait("Classification", "N")]
    public async Task No_credit_term_option_can_replace_the_previous_seven_day_term()
    {
        using var f = new RetailerFixture(RetailerStatuses.Active); f.CreditChanged(await f.Credit(days: 0), days: 0);
    }

    [Fact, Trait("CaseId", "RETAILER-UPDATECREDITTERMS-04"), Trait("Classification", "A")]
    public async Task Missing_retailer_is_reported_without_audit()
    {
        using var f = new RetailerFixture(RetailerStatuses.Active); f.Store.Row = null; await f.Error(() => f.Credit(), "not_found", "Retailer was not found.");
    }

    [Fact, Trait("CaseId", "RETAILER-UPDATECREDITTERMS-05"), Trait("Classification", "A")]
    public async Task Inactive_retailer_cannot_have_credit_terms_changed()
    {
        using var f = new RetailerFixture(RetailerStatuses.Inactive); await f.Error(() => f.Credit(), "invalid_transition", "Credit terms can be updated only for an active Retailer.");
    }

    [Fact, Trait("CaseId", "RETAILER-UPDATECREDITTERMS-06"), Trait("Classification", "A")]
    public async Task Blank_reason_is_rejected_before_changing_credit_fields()
    {
        using var f = new RetailerFixture(RetailerStatuses.Active); await f.Error(() => f.Credit(reason: "  "), "validation_error", "A reason is required when changing credit terms."); Assert.Equal(7, f.Row.CreditTermDays); Assert.Equal(5000m, f.Row.CreditLimit);
    }

    [Fact, Trait("CaseId", "RETAILER-UPDATECREDITTERMS-07"), Trait("Classification", "B")]
    public async Task Credit_limit_one_cent_below_zero_is_rejected_before_lookup()
    {
        using var f = new RetailerFixture(RetailerStatuses.Active); await f.Error(() => f.Credit(limit: -.01m), "validation_error", "Credit limit cannot be negative."); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "RETAILER-UPDATECREDITTERMS-08"), Trait("Classification", "B")]
    public async Task Zero_credit_limit_is_accepted()
    {
        using var f = new RetailerFixture(RetailerStatuses.Active); f.CreditChanged(await f.Credit(limit: 0), limit: 0);
    }

    [Fact, Trait("CaseId", "RETAILER-UPDATECREDITTERMS-09"), Trait("Classification", "B")]
    public async Task Reason_at_2000_characters_is_accepted()
    {
        using var f = new RetailerFixture(RetailerStatuses.Active); var reason = new string('r', 2000); f.CreditChanged(await f.Credit(reason: reason), reason: reason);
    }

    [Fact, Trait("CaseId", "RETAILER-UPDATECREDITTERMS-10"), Trait("Classification", "B")]
    public async Task Reason_at_2001_characters_is_rejected_without_mutation()
    {
        using var f = new RetailerFixture(RetailerStatuses.Active); await f.Error(() => f.Credit(reason: new string('r', 2001)), "validation_error", "Credit-term update reason cannot exceed 2000 characters."); Assert.Equal(7, f.Row.CreditTermDays); Assert.Equal(5000m, f.Row.CreditLimit);
    }

}

[Trait("ProductionMethod", "RetailerService.ResolveMlorAsync(Guid retailerId, Guid productId, Guid actorUserId, string actorRole, CancellationToken cancellationToken)")]
public sealed class RetailerResolveMlorTests
{
    [Fact, Trait("CaseId", "RETAILER-RESOLVEMLOR-01"), Trait("Classification", "N")]
    public async Task SKU_rule_takes_priority_over_category_and_system_defaults()
    {
        using var f = new RetailerFixture(RetailerStatuses.Draft); var sku = f.Mlor(product: ProductId, ratio: .5m); f.Config(BusinessConfigurationKeys.DefaultMlorRatio, "0.2"); var result = await f.Resolve(); Assert.Equal(Id, result.RetailerId); Assert.Equal(ProductId, result.ProductId); Assert.Equal("Sku", result.SourceScope); Assert.Equal(sku.Id, result.SourceRuleId); Assert.Equal(2, result.SourceVersion); Assert.Equal(null, result.ProductCategoryId); Assert.Equal(.5m, result.MinimumLifeRatio); Assert.Null(result.MinimumLifeHours); Assert.Equal(Now, result.ResolvedAt); f.NoWrites();
    }

    [Fact, Trait("CaseId", "RETAILER-RESOLVEMLOR-02"), Trait("Classification", "N")]
    public async Task Direct_category_rule_is_selected_before_ancestor_rules()
    {
        using var f = new RetailerFixture(RetailerStatuses.Draft); f.Mlor(category: Parent, ratio: .4m); var result = await f.Resolve(); Assert.Equal(Id, result.RetailerId); Assert.Equal(ProductId, result.ProductId); Assert.Equal("Category", result.SourceScope); Assert.Equal(f.Store.Mlors[0].Id, result.SourceRuleId); Assert.Equal(2, result.SourceVersion); Assert.Equal(Category, result.ProductCategoryId); Assert.Equal(.25m, result.MinimumLifeRatio); Assert.Null(result.MinimumLifeHours); Assert.Equal(Now, result.ResolvedAt); f.NoWrites();
    }

    [Fact, Trait("CaseId", "RETAILER-RESOLVEMLOR-03"), Trait("Classification", "N")]
    public async Task Ancestor_category_rule_applies_when_the_product_category_has_no_rule()
    {
        using var f = new RetailerFixture(RetailerStatuses.Draft); f.Store.Mlors.Clear(); var parent = f.Mlor(category: Parent, ratio: .4m); var result = await f.Resolve(); Assert.Equal(Id, result.RetailerId); Assert.Equal(ProductId, result.ProductId); Assert.Equal("Category", result.SourceScope); Assert.Equal(parent.Id, result.SourceRuleId); Assert.Equal(2, result.SourceVersion); Assert.Equal(Parent, result.ProductCategoryId); Assert.Equal(.4m, result.MinimumLifeRatio); Assert.Null(result.MinimumLifeHours); Assert.Equal(Now, result.ResolvedAt); f.NoWrites();
    }

    [Fact, Trait("CaseId", "RETAILER-RESOLVEMLOR-04"), Trait("Classification", "N")]
    public async Task Category_default_precedes_the_system_default()
    {
        using var f = new RetailerFixture(RetailerStatuses.Draft); f.Store.Mlors.Clear(); var category = f.Store.Categories.Single(c => c.Id == Category); category.DefaultMlorRatio = .4m; category.DefaultMlorVersion = 4; f.Config(BusinessConfigurationKeys.DefaultMlorRatio, "0.2"); var result = await f.Resolve(); Assert.Equal(Id, result.RetailerId); Assert.Equal(ProductId, result.ProductId); Assert.Equal(CategoryDefaultMlor.Scope, result.SourceScope); Assert.Equal(null, result.SourceRuleId); Assert.Equal(4, result.SourceVersion); Assert.Equal(Category, result.ProductCategoryId); Assert.Equal(.4m, result.MinimumLifeRatio); Assert.Null(result.MinimumLifeHours); Assert.Equal(Now, result.ResolvedAt); f.NoWrites();
    }

    [Fact, Trait("CaseId", "RETAILER-RESOLVEMLOR-05"), Trait("Classification", "A")]
    public async Task Retailer_outside_the_visible_result_cannot_be_resolved()
    {
        using var f = new RetailerFixture(RetailerStatuses.Draft); f.Store.Visible = false; f.Row.DeclaredByUserId = AccountId; f.Store.Territory = false; await f.Error(() => f.Resolve(), "not_found", "Retailer was not found."); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "FindProductAsync");
    }

    [Fact, Trait("CaseId", "RETAILER-RESOLVEMLOR-06"), Trait("Classification", "A")]
    public async Task Unknown_product_is_reported_after_retailer_visibility_check()
    {
        using var f = new RetailerFixture(RetailerStatuses.Draft); f.Store.Product = null; await f.Error(() => f.Resolve(), "not_found", "Product was not found.");
    }

    [Fact, Trait("CaseId", "RETAILER-RESOLVEMLOR-07"), Trait("Classification", "B")]
    public async Task Root_category_with_zero_ancestors_falls_back_to_the_system_default()
    {
        using var f = new RetailerFixture(RetailerStatuses.Draft); f.Store.Mlors.Clear(); f.Store.Product!.ProductCategoryId = Parent; f.Config(BusinessConfigurationKeys.DefaultMlorRatio, "0.2"); var result = await f.Resolve(); Assert.Equal(Id, result.RetailerId); Assert.Equal(ProductId, result.ProductId); Assert.Equal("Default", result.SourceScope); Assert.Equal(null, result.SourceRuleId); Assert.Equal(3, result.SourceVersion); Assert.Equal(null, result.ProductCategoryId); Assert.Equal(.2m, result.MinimumLifeRatio); Assert.Null(result.MinimumLifeHours); Assert.Equal(Now, result.ResolvedAt); f.NoWrites();
    }

    [Fact, Trait("CaseId", "RETAILER-RESOLVEMLOR-08"), Trait("Classification", "B")]
    public async Task Zero_matching_default_configuration_is_reported()
    {
        using var f = new RetailerFixture(RetailerStatuses.Draft); f.Store.Mlors.Clear(); await f.Error(() => f.Resolve(), "invalid_transition", "No default MLOR configuration is active.");
    }

    [Fact, Trait("CaseId", "RETAILER-RESOLVEMLOR-09"), Trait("Classification", "B")]
    public async Task Default_ratio_at_zero_is_rejected_by_the_open_interval()
    {
        using var f = new RetailerFixture(RetailerStatuses.Draft); f.Store.Mlors.Clear(); f.Config(BusinessConfigurationKeys.DefaultMlorRatio, "0"); await f.Error(() => f.Resolve(), "invalid_transition", "The default MLOR configuration is invalid.");
    }

    [Fact, Trait("CaseId", "RETAILER-RESOLVEMLOR-10"), Trait("Classification", "B")]
    public async Task Default_ratio_at_one_is_rejected_by_the_open_interval()
    {
        using var f = new RetailerFixture(RetailerStatuses.Draft); f.Store.Mlors.Clear(); f.Config(BusinessConfigurationKeys.DefaultMlorRatio, "1"); await f.Error(() => f.Resolve(), "invalid_transition", "The default MLOR configuration is invalid.");
    }

}
