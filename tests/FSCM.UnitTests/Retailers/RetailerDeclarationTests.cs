using FSCM.Application.Features.Retailers;
using static FSCM.UnitTests.Retailers.RetailerFixture;

namespace FSCM.UnitTests.Retailers;

[Trait("ProductionMethod", "RetailerService.DeclareAsync(Guid actorUserId, Guid regionId, Guid salesGroupId, string name, string contactName, string phone, string email, string? address, string retailerType, decimal forecastRevenue, decimal storeSizeSquareMeters, decimal purchasingCapacity, int purchaseFrequencyPerMonth, int requestedCreditTermDays, string? assessmentNote, decimal? latitude, decimal? longitude, string? providerPlaceId, IReadOnlyCollection<RetailerMlorData>? mlorDeclarations, bool submitForReview, CancellationToken cancellationToken)")]
public sealed class RetailerDeclareTests
{
    [Fact, Trait("CaseId", "RETAILER-DECLARE-01"), Trait("Classification", "N")]
    public async Task Draft_declaration_creates_contact_and_territory_without_a_login_account()
    {
        using var f = new RetailerFixture(RetailerStatuses.Draft); f.Fresh(); f.Created(await f.Declare()); Assert.Empty(f.Store.Mlors); Assert.Null(f.Row.UserAccountId);
    }

    [Fact, Trait("CaseId", "RETAILER-DECLARE-02"), Trait("Classification", "N")]
    public async Task Submitted_declaration_with_a_category_MLOR_enters_pending_review()
    {
        using var f = new RetailerFixture(RetailerStatuses.Draft); f.Fresh(); var result = await f.Declare(mlors: [new(Category, null, .25m, null)], submit: true); f.Created(result, RetailerStatuses.PendingApproval);
        var rule = Assert.Single(f.Store.AddedMlors); Assert.Equal(f.Row.Id, rule.RetailerId); Assert.Equal(Category, rule.ProductCategoryId); Assert.Equal(.25m, rule.MinimumLifeRatio); Assert.Equal(1, rule.Version); Assert.True(rule.IsActive); Assert.True(result.CanSubmitForReview);
    }

    [Fact, Trait("CaseId", "RETAILER-DECLARE-03"), Trait("Classification", "N")]
    public async Task Coordinates_create_a_manual_location_for_the_new_declaration()
    {
        using var f = new RetailerFixture(RetailerStatuses.Draft); f.Fresh(); var result = await f.Declare(f.ProfileData with { Latitude = 10.5m, Longitude = 106.7m, ProviderPlaceId = " PLACE " }); f.Created(result);
        var location = Assert.Single(f.Store.AddedLocations); Assert.Equal(f.Row.Id, location.RetailerId); Assert.Equal(10.5m, location.Latitude); Assert.Equal(106.7m, location.Longitude); Assert.Equal(1, location.Version); Assert.Equal("Manual", location.Provider); Assert.Equal("PLACE", location.ProviderPlaceId); Assert.Equal(Now, location.CreatedAt); Assert.Equal(10.5m, result.Latitude);
    }

    [Fact, Trait("CaseId", "RETAILER-DECLARE-04"), Trait("Classification", "A")]
    public async Task Sales_outside_the_active_group_cannot_declare_a_store()
    {
        using var f = new RetailerFixture(RetailerStatuses.Draft); f.Fresh(); f.Store.Territory = false; await f.Error(() => f.Declare(), "forbidden", "Sales can only declare a Retailer in their active Sales group's territory."); Assert.Single(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "RETAILER-DECLARE-05"), Trait("Classification", "A")]
    public async Task Existing_account_phone_is_reported_before_allocating_a_declaration_code()
    {
        using var f = new RetailerFixture(RetailerStatuses.Draft); f.Fresh(); f.Store.Accounts.Add(RetailerFixture.Account(AccountId, "other@example.test", "0902223333")); await f.Error(() => f.Declare(), "conflict", "Số điện thoại này đã được dùng cho một điểm bán hoặc tài khoản khác. Vui lòng nhập số điện thoại khác."); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "NextDeclarationCodeAsync");
    }

    [Fact, Trait("CaseId", "RETAILER-DECLARE-06"), Trait("Classification", "A")]
    public async Task Invalid_email_is_rejected_before_any_declaration_is_staged()
    {
        using var f = new RetailerFixture(RetailerStatuses.Draft); f.Fresh(); await f.Error(() => f.Declare(f.ProfileData with { Email = "invalid-email" }), "validation_error", "Email is invalid."); Assert.Equal(1, f.Store.Calls.Count);
    }

    [Fact, Trait("CaseId", "RETAILER-DECLARE-07"), Trait("Classification", "B")]
    public async Task Retailer_name_at_two_characters_is_accepted()
    {
        using var f = new RetailerFixture(RetailerStatuses.Draft); f.Fresh(); f.Created(await f.Declare(f.ProfileData with { Name = " AB " }), name: "AB");
    }

    [Fact, Trait("CaseId", "RETAILER-DECLARE-08"), Trait("Classification", "B")]
    public async Task Retailer_name_at_one_character_is_rejected()
    {
        using var f = new RetailerFixture(RetailerStatuses.Draft); f.Fresh(); await f.Error(() => f.Declare(f.ProfileData with { Name = "A" }), "validation_error", "Retailer name must contain at least 2 characters.");
    }

    [Fact, Trait("CaseId", "RETAILER-DECLARE-09"), Trait("Classification", "B")]
    public async Task Zero_forecast_revenue_is_valid_for_a_draft_declaration()
    {
        using var f = new RetailerFixture(RetailerStatuses.Draft); f.Fresh(); f.Created(await f.Declare(f.ProfileData with { ForecastRevenue = 0 }), revenue: 0);
    }

    [Fact, Trait("CaseId", "RETAILER-DECLARE-10"), Trait("Classification", "B")]
    public async Task Zero_store_size_is_rejected_before_a_declaration_is_staged()
    {
        using var f = new RetailerFixture(RetailerStatuses.Draft); f.Fresh(); await f.Error(() => f.Declare(f.ProfileData with { StoreSizeSquareMeters = 0 }), "validation_error", "Revenue and capacity cannot be negative, and store size must be positive.");
    }

}

[Trait("ProductionMethod", "RetailerService.CreateByAdminAsync(Guid actorUserId, Guid regionId, Guid salesGroupId, string name, string contactName, string phone, string email, string? address, string retailerType, decimal forecastRevenue, decimal storeSizeSquareMeters, decimal purchasingCapacity, int purchaseFrequencyPerMonth, string? assessmentNote, decimal? latitude, decimal? longitude, string? providerPlaceId, IReadOnlyCollection<RetailerMlorData>? mlorDeclarations, CancellationToken cancellationToken)")]
public sealed class RetailerCreateByAdminTests
{
    [Fact, Trait("CaseId", "RETAILER-CREATEBYADMIN-01"), Trait("Classification", "N")]
    public async Task Admin_creation_enters_pending_review_without_requiring_an_MLOR_entry()
    {
        using var f = new RetailerFixture(RetailerStatuses.Draft); f.Fresh(); var result = await f.AdminCreate(); f.Created(result, RetailerStatuses.PendingApproval, true); Assert.Empty(result.MlorDeclarations); Assert.False(result.CanSubmitForReview); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "CanDeclareForGroupAsync");
    }

    [Fact, Trait("CaseId", "RETAILER-CREATEBYADMIN-02"), Trait("Classification", "N")]
    public async Task Admin_can_attach_an_SKU_MLOR_while_creating_the_pending_declaration()
    {
        using var f = new RetailerFixture(RetailerStatuses.Draft); f.Fresh(); var result = await f.AdminCreate(mlors: [new(null, ProductId, .5m, 24)]); f.Created(result, RetailerStatuses.PendingApproval, true); var rule = Assert.Single(f.Store.AddedMlors); Assert.Equal(ProductId, rule.ProductId); Assert.Equal(24, rule.MinimumLifeHours); Assert.Equal(1, rule.Version); Assert.True(result.CanSubmitForReview);
    }

    [Fact, Trait("CaseId", "RETAILER-CREATEBYADMIN-03"), Trait("Classification", "N")]
    public async Task Admin_creation_stores_manual_location_metadata()
    {
        using var f = new RetailerFixture(RetailerStatuses.Draft); f.Fresh(); var result = await f.AdminCreate(f.ProfileData with { Latitude = 11, Longitude = 107 }); f.Created(result, RetailerStatuses.PendingApproval, true); var location = Assert.Single(f.Store.AddedLocations); Assert.Equal(f.Row.Id, location.RetailerId); Assert.Equal(11m, result.Latitude); Assert.Equal(107m, result.Longitude); Assert.Equal("Manual", location.Provider); Assert.Null(location.ProviderPlaceId);
    }

    [Fact, Trait("CaseId", "RETAILER-CREATEBYADMIN-04"), Trait("Classification", "A")]
    public async Task Inactive_sales_group_is_rejected_before_input_validation()
    {
        using var f = new RetailerFixture(RetailerStatuses.Draft); f.Fresh(); f.Store.ActiveGroup = false; await f.Error(() => f.AdminCreate(), "validation_error", "Nhóm Sales không hoạt động hoặc không thuộc khu vực đã chọn."); Assert.Single(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "RETAILER-CREATEBYADMIN-05"), Trait("Classification", "A")]
    public async Task Duplicate_account_email_is_reported_before_a_new_code_is_allocated()
    {
        using var f = new RetailerFixture(RetailerStatuses.Draft); f.Fresh(); f.Store.Accounts.Add(RetailerFixture.Account(AccountId, "updated@example.test", "0909999999")); await f.Error(() => f.AdminCreate(), "conflict", "Email này đã được dùng cho một điểm bán hoặc tài khoản khác. Vui lòng nhập email khác."); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "NextDeclarationCodeAsync");
    }

    [Fact, Trait("CaseId", "RETAILER-CREATEBYADMIN-06"), Trait("Classification", "A")]
    public async Task Blank_contact_name_is_rejected_without_creating_a_retailer()
    {
        using var f = new RetailerFixture(RetailerStatuses.Draft); f.Fresh(); await f.Error(() => f.AdminCreate(f.ProfileData with { ContactName = " " }), "validation_error", "Contact name is required.");
    }

    [Fact, Trait("CaseId", "RETAILER-CREATEBYADMIN-07"), Trait("Classification", "B")]
    public async Task Retailer_name_at_200_characters_is_accepted()
    {
        using var f = new RetailerFixture(RetailerStatuses.Draft); f.Fresh(); var name = new string('n', 200); f.Created(await f.AdminCreate(f.ProfileData with { Name = name }), RetailerStatuses.PendingApproval, true, name);
    }

    [Fact, Trait("CaseId", "RETAILER-CREATEBYADMIN-08"), Trait("Classification", "B")]
    public async Task Retailer_name_at_201_characters_is_rejected()
    {
        using var f = new RetailerFixture(RetailerStatuses.Draft); f.Fresh(); await f.Error(() => f.AdminCreate(f.ProfileData with { Name = new string('n', 201) }), "validation_error", "Retailer name cannot exceed 200 characters.");
    }

    [Fact, Trait("CaseId", "RETAILER-CREATEBYADMIN-09"), Trait("Classification", "B")]
    public async Task Zero_purchasing_capacity_is_accepted()
    {
        using var f = new RetailerFixture(RetailerStatuses.Draft); f.Fresh(); var result = await f.AdminCreate(f.ProfileData with { PurchasingCapacity = 0 }); Assert.Equal(0m, result.PurchasingCapacity); Assert.Equal(0m, f.Row.PurchasingCapacity); Assert.Equal(RetailerStatuses.PendingApproval, result.Status); Assert.Equal(1, f.Store.Saves); Assert.Single(f.Store.AddedRetailers); Assert.Single(f.Store.AddedContacts); Assert.Empty(f.Store.AddedAccounts); f.Tokens();
    }

    [Fact, Trait("CaseId", "RETAILER-CREATEBYADMIN-10"), Trait("Classification", "B")]
    public async Task Purchase_frequency_zero_is_rejected_before_creating_a_retailer()
    {
        using var f = new RetailerFixture(RetailerStatuses.Draft); f.Fresh(); await f.Error(() => f.AdminCreate(f.ProfileData with { PurchaseFrequencyPerMonth = 0 }), "validation_error", "Purchase frequency must be greater than zero.");
    }

}

[Trait("ProductionMethod", "RetailerService.UpdateDeclarationAsync(Guid retailerId, Guid actorUserId, string name, string contactName, string phone, string email, string? address, string retailerType, decimal forecastRevenue, decimal storeSizeSquareMeters, decimal purchasingCapacity, int purchaseFrequencyPerMonth, int requestedCreditTermDays, string? assessmentNote, decimal? latitude, decimal? longitude, string? providerPlaceId, IReadOnlyCollection<RetailerMlorData>? mlorDeclarations, bool submitForReview, CancellationToken cancellationToken)")]
public sealed class RetailerUpdateDeclarationTests
{
    [Fact, Trait("CaseId", "RETAILER-UPDATEDECLARATION-01"), Trait("Classification", "N")]
    public async Task Draft_contact_and_assessment_are_updated_while_existing_MLOR_is_retained()
    {
        using var f = new RetailerFixture(RetailerStatuses.Draft); var rule = f.Store.Mlors.Single(); f.Edited(await f.Edit()); Assert.Same(rule, f.Store.Mlors.Single()); Assert.True(rule.IsActive); Assert.Equal(2, rule.Version);
    }

    [Fact, Trait("CaseId", "RETAILER-UPDATEDECLARATION-02"), Trait("Classification", "N")]
    public async Task Rejected_declaration_can_be_updated_and_resubmitted_with_review_fields_cleared()
    {
        using var f = new RetailerFixture(RetailerStatuses.Rejected); f.Row.ReviewedAt = Now.AddDays(-1); f.Row.ReviewedByUserId = AccountId; f.Row.ReviewReason = "Rejected"; f.Edited(await f.Edit(submit: true), RetailerStatuses.PendingApproval);
    }

    [Fact, Trait("CaseId", "RETAILER-UPDATEDECLARATION-03"), Trait("Classification", "N")]
    public async Task Changing_an_MLOR_ratio_closes_the_old_version_and_creates_the_next_version()
    {
        using var f = new RetailerFixture(RetailerStatuses.Draft); var old = f.Store.Mlors.Single(); f.Edited(await f.Edit(mlors: [new(Category, null, .5m, null)]), replaced: true);
        Assert.False(old.IsActive); Assert.Equal(Now, old.EffectiveTo); Assert.Equal(2, old.Version); var current = Assert.Single(f.Store.AddedMlors); Assert.Equal(3, current.Version); Assert.True(current.IsActive); Assert.Equal(.5m, current.MinimumLifeRatio); Assert.Equal(Now, current.EffectiveFrom); Assert.Equal(Actor, current.UpdatedByUserId);
    }

    [Fact, Trait("CaseId", "RETAILER-UPDATEDECLARATION-04"), Trait("Classification", "A")]
    public async Task Missing_declaration_is_reported_before_contact_lookup()
    {
        using var f = new RetailerFixture(RetailerStatuses.Draft); f.Store.Row = null; await f.Error(() => f.Edit(), "not_found", "Retailer was not found."); Assert.Single(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "RETAILER-UPDATEDECLARATION-05"), Trait("Classification", "A")]
    public async Task Another_declarer_cannot_update_the_draft()
    {
        using var f = new RetailerFixture(RetailerStatuses.Draft); f.Row.DeclaredByUserId = Guid.Parse("b1000000-0000-0000-0000-000000000010"); await f.Error(() => f.Edit(), "forbidden", "Only the declaring Sales user can update this declaration."); Assert.Single(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "RETAILER-UPDATEDECLARATION-06"), Trait("Classification", "A")]
    public async Task Active_retailer_cannot_be_changed_through_the_declaration_endpoint()
    {
        using var f = new RetailerFixture(RetailerStatuses.Active); await f.Error(() => f.Edit(), "invalid_transition", "Only draft or rejected declarations can be updated.");
    }

    [Fact, Trait("CaseId", "RETAILER-UPDATEDECLARATION-07"), Trait("Classification", "B")]
    public async Task SKU_minimum_life_hours_at_zero_are_accepted()
    {
        using var f = new RetailerFixture(RetailerStatuses.Draft); f.Edited(await f.Edit(mlors: [new(null, ProductId, .5m, 0)]), replaced: true); var current = Assert.Single(f.Store.AddedMlors); Assert.Equal(0, current.MinimumLifeHours); Assert.Equal(1, current.Version); Assert.Equal(ProductId, current.ProductId);
    }

    [Fact, Trait("CaseId", "RETAILER-UPDATEDECLARATION-08"), Trait("Classification", "B")]
    public async Task SKU_minimum_life_hours_equal_to_shelf_life_are_accepted()
    {
        using var f = new RetailerFixture(RetailerStatuses.Draft); f.Edited(await f.Edit(mlors: [new(null, ProductId, .5m, 1440)]), replaced: true); Assert.Equal(1440, Assert.Single(f.Store.AddedMlors).MinimumLifeHours);
    }

    [Fact, Trait("CaseId", "RETAILER-UPDATEDECLARATION-09"), Trait("Classification", "B")]
    public async Task SKU_minimum_life_hours_above_shelf_life_are_rejected_after_profile_fields_are_staged()
    {
        using var f = new RetailerFixture(RetailerStatuses.Draft); await f.Error(() => f.Edit(mlors: [new(null, ProductId, .5m, 1441)]), "validation_error", "Minimum life hours must be within the SKU shelf life."); Assert.Equal("Updated store", f.Row.Name); Assert.Equal("updated@example.test", f.Store.Contact!.Email); Assert.True(f.Store.Mlors.Single().IsActive);
    }

    [Fact, Trait("CaseId", "RETAILER-UPDATEDECLARATION-10"), Trait("Classification", "B")]
    public async Task Incoming_MLOR_ratio_zero_is_rejected_without_replacing_existing_rules()
    {
        using var f = new RetailerFixture(RetailerStatuses.Draft); await f.Error(() => f.Edit(mlors: [new(Category, null, 0, null)]), "validation_error", "MLOR ratio must be greater than 0 and less than 1."); Assert.Equal("Updated store", f.Row.Name); Assert.True(f.Store.Mlors.Single().IsActive);
    }

}
