using FSCM.Application.Features.Retailers;
using FSCM.Domain.Entities;
using static FSCM.UnitTests.Retailers.RetailerFixture;

namespace FSCM.UnitTests.Retailers;

[Trait("ProductionMethod", "RetailerService.UpdateProfileAsync(Guid retailerId, Guid actorUserId, string actorRole, UpdateRetailerProfileData data, CancellationToken cancellationToken)")]
public sealed class RetailerProfileTests
{
    [Fact, Trait("CaseId", "RETAILER-PROFILE-01"), Trait("Classification", "N")]
    public async Task Linked_contact_profile_is_normalized_without_reopening_review_or_changing_agreed_credit()
    {
        using var f = new RetailerFixture(RetailerStatuses.Active); f.Row.ReviewedByUserId = AccountId; f.Row.ReviewedAt = Now.AddDays(-2); f.Row.ReviewReason = "Approved";
        f.Profiled(await f.Profile()); Assert.Equal(AccountId, f.Row.ReviewedByUserId); Assert.Equal(Now.AddDays(-2), f.Row.ReviewedAt); Assert.Equal("Approved", f.Row.ReviewReason);
        Assert.Empty(f.Store.AddedLocations); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "FindLocationForUpdateAsync");
    }
    [Fact, Trait("CaseId", "RETAILER-PROFILE-02"), Trait("Classification", "N")]
    public async Task Pending_declaration_contact_is_updated_without_creating_an_account_link()
    {
        using var f = new RetailerFixture(RetailerStatuses.PendingApproval); var account = f.Store.Accounts.Single();
        f.Profiled(await f.Profile(), RetailerStatuses.PendingApproval); Assert.Null(f.Row.UserAccountId); Assert.Equal("contact@example.test", account.Email); Assert.Equal(Now.AddDays(-3), account.UpdatedAt);
        Assert.DoesNotContain(f.Store.Calls, c => c.Method == "FindContactAccountForUpdateAsync");
    }
    [Fact, Trait("CaseId", "RETAILER-PROFILE-03"), Trait("Classification", "N")]
    public async Task Existing_location_version_is_incremented_and_provider_identity_is_preserved()
    {
        using var f = new RetailerFixture(RetailerStatuses.Active); var location = new MapLocation { Id = Guid.NewGuid(), RetailerId = Id, Latitude = 10, Longitude = 106,
            Version = 2, Provider = "VietMap", ProviderPlaceId = "OLD", NormalizedAt = Now.AddDays(-1), CreatedAt = Now.AddDays(-10), UpdatedAt = Now.AddDays(-1) }; f.Store.Location = location;
        var result = await f.Profile(f.ProfileData with { Latitude = 20, Longitude = 110, ProviderPlaceId = " PLACE " }); f.Profiled(result);
        Assert.Same(location, f.Store.Location); Assert.Equal(3, location.Version); Assert.Equal(20m, location.Latitude); Assert.Equal(110m, location.Longitude); Assert.Equal("VietMap", location.Provider); Assert.Equal("PLACE", location.ProviderPlaceId);
        Assert.Null(location.NormalizedAt); Assert.Equal(Now.AddDays(-10), location.CreatedAt); Assert.Equal(Now, location.UpdatedAt); Assert.Empty(f.Store.AddedLocations); Assert.Equal(20m, result.Latitude); Assert.Equal(3, result.LocationVersion);
    }
    [Fact, Trait("CaseId", "RETAILER-PROFILE-04"), Trait("Classification", "A")]
    public async Task Unknown_retailer_is_reported_before_profile_validation()
    {
        using var f = new RetailerFixture(); f.Store.Row = null; await f.Error(() => f.Profile(), "not_found", "Retailer was not found."); Assert.Single(f.Store.Calls);
    }
    [Fact, Trait("CaseId", "RETAILER-PROFILE-05"), Trait("Classification", "A")]
    public async Task Phone_used_by_another_account_is_reported_with_its_field_identifier()
    {
        using var f = new RetailerFixture(RetailerStatuses.Active); f.Store.Accounts.Add(RetailerFixture.Account(Guid.Parse("b1000000-0000-0000-0000-000000000011"), "other@example.test", "0902223333"));
        var error = await Assert.ThrowsAsync<RetailerOperationException>(() => f.Profile()); Assert.Equal("conflict", error.Code); Assert.Equal("phone", error.Field);
        Assert.Equal("Số điện thoại này đã được dùng cho một điểm bán hoặc tài khoản khác. Vui lòng nhập số điện thoại khác.", error.Message); Assert.Equal("Corner store", f.Row.Name); Assert.Equal("Contact", f.Store.Accounts[0].FullName); f.NoWrites();
    }
    [Fact, Trait("CaseId", "RETAILER-PROFILE-06"), Trait("Classification", "A")]
    public async Task Latitude_without_longitude_is_rejected_before_mutating_profile_or_location()
    {
        using var f = new RetailerFixture(RetailerStatuses.Active); await f.Error(() => f.Profile(f.ProfileData with { Latitude = 20 }), "validation_error", "Latitude and longitude must be supplied together.");
        Assert.Equal("Corner store", f.Row.Name); Assert.Null(f.Store.Location); Assert.Equal("Contact", f.Store.Accounts.Single().FullName);
    }
    [Fact, Trait("CaseId", "RETAILER-PROFILE-07"), Trait("Classification", "B")]
    public async Task Retailer_name_at_200_characters_is_accepted_after_trimming()
    {
        using var f = new RetailerFixture(RetailerStatuses.Active); var name = new string('n', 200); f.Profiled(await f.Profile(f.ProfileData with { Name = " " + name + " " }), name: name);
    }
    [Fact, Trait("CaseId", "RETAILER-PROFILE-08"), Trait("Classification", "B")]
    public async Task Retailer_name_at_201_characters_is_rejected_before_duplicate_checks()
    {
        using var f = new RetailerFixture(RetailerStatuses.Active); await f.Error(() => f.Profile(f.ProfileData with { Name = new string('n', 201) }), "validation_error", "Retailer name cannot exceed 200 characters.");
        Assert.Single(f.Store.Calls); Assert.Equal("Corner store", f.Row.Name);
    }
    [Fact, Trait("CaseId", "RETAILER-PROFILE-09"), Trait("Classification", "B")]
    public async Task Latitude_at_90_degrees_creates_a_manual_location_at_version_one()
    {
        using var f = new RetailerFixture(RetailerStatuses.Active); var result = await f.Profile(f.ProfileData with { Latitude = 90, Longitude = 106, ProviderPlaceId = " EDGE " }); f.Profiled(result);
        var location = Assert.Single(f.Store.AddedLocations); Assert.NotEqual(Guid.Empty, location.Id); Assert.Equal(Id, location.RetailerId); Assert.Equal(90m, location.Latitude); Assert.Equal(106m, location.Longitude);
        Assert.Equal(1, location.Version); Assert.Equal("Manual", location.Provider); Assert.Equal("EDGE", location.ProviderPlaceId); Assert.Equal(Now, location.CreatedAt); Assert.Equal(Now, location.UpdatedAt); Assert.Equal(90m, result.Latitude); Assert.Equal(1, result.LocationVersion);
    }
    [Fact, Trait("CaseId", "RETAILER-PROFILE-10"), Trait("Classification", "B")]
    public async Task Latitude_above_90_degrees_is_rejected_before_any_location_or_contact_change()
    {
        using var f = new RetailerFixture(RetailerStatuses.Active); await f.Error(() => f.Profile(f.ProfileData with { Latitude = 90.0001m, Longitude = 106 }), "validation_error", "Retailer coordinates are outside the valid range.");
        Assert.Null(f.Store.Location); Assert.Equal("Corner store", f.Row.Name); Assert.Equal("Contact", f.Store.Accounts.Single().FullName);
    }
}
