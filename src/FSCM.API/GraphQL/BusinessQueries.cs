using FSCM.API.Controllers;
using FSCM.Infrastructure.Maps;
using FSCM.Application.Features.Complaints;
using FSCM.Application.Features.Identity;
using FSCM.Application.Features.Loyalty;
using FSCM.Application.Features.Promotions;
using FSCM.Application.Features.Retailers;
using FSCM.Application.Features.Storage;
using FSCM.Application.Features.WarehouseConfiguration;
using FSCM.Persistence.DbContexts;
using HotChocolate.Authorization;

namespace FSCM.API.GraphQL;

public sealed partial class SystemQuery
{
    [Authorize]
    public Task<AuthenticatedUser> Viewer([Service] IdentityService service,
        [Service] IHttpContextAccessor http, CancellationToken ct) =>
        service.GetCurrentUserAsync(CurrentUser.Id(http), ct);

    [Authorize(Policy = "operation:Complaints.ListEvidence")]
    public Task<IReadOnlyCollection<ComplaintEvidenceResult>> ComplaintEvidenceReads(Guid id, [Service] ComplaintService service,
        [Service] IHttpContextAccessor http, CancellationToken ct) =>
        service.ListEvidenceAsync(id, CurrentUser.Id(http), CurrentUser.Role(http), ct);

    [Authorize(Policy = "operation:Refunds.EvidenceUrl")]
    public string? RefundEvidenceReadUrl(string reference, [Service] ImageUploadService images) =>
        RefundsController.ReadEvidenceUrl(images, reference).Url;

    [Authorize(Policy = "operation:FmcgCategoryCatalog.Get")]
    public Task<FmcgCategoryCatalogResult> FmcgCategoryCatalog([Service] AppDbContext db, CancellationToken ct) =>
        FmcgCategoryCatalogController.ReadCurrentAsync(db, ct);

    [Authorize(Policy = "operation:FmcgCategoryCatalog.History")]
    public Task<IReadOnlyCollection<FmcgCategoryCatalogVersionResult>> FmcgCategoryCatalogHistory([Service] AppDbContext db, CancellationToken ct) =>
        FmcgCategoryCatalogController.ReadHistoryAsync(db, ct);

    [Authorize(Policy = "operation:Promotions.Get")]
    public Task<PromotionResult> PromotionRead(Guid id, [Service] PromotionService service, CancellationToken ct) =>
        service.GetAsync(id, ct);

    [Authorize(Policy = "operation:BatchDiscounts.Suggestions")]
    public Task<IReadOnlyCollection<BatchDiscountSuggestionResult>> BatchDiscountSuggestions(
        [Service] PromotionService service, CancellationToken ct) =>
        service.ListBatchSuggestionsAsync(null, null, ct);

    [Authorize(Policy = "operation:MlorConfigurations.List")]
    public Task<IReadOnlyCollection<MlorResult>> MlorConfigurationReads(Guid retailerId, bool includeInactive,
        [Service] WarehouseConfigurationService service, CancellationToken ct) =>
        service.ListMlorAsync(retailerId, null, null, includeInactive, ct);

    [Authorize(Policy = "operation:Retailers.CheckOrderEligibility")]
    public Task<RetailerOrderEligibility> OrderEligibility(Guid retailerId, [Service] RetailerService service,
        [Service] IHttpContextAccessor http, CancellationToken ct) =>
        service.CheckOrderEligibilityAsync(CurrentUser.Id(http), retailerId, ct);

    [Authorize(Policy = "operation:LoyaltyCards.List")]
    public Task<IReadOnlyCollection<LoyaltyCardResult>> LoyaltyCardReads([Service] LoyaltyCardService service,
        [Service] IHttpContextAccessor http, CancellationToken ct) =>
        service.ListAsync(CurrentUser.Id(http), CurrentUser.Role(http), ct);

    [Authorize(Policy = "operation:LoyaltyCards.Get")]
    public Task<LoyaltyCardResult> LoyaltyCardRead(Guid id, [Service] LoyaltyCardService service,
        [Service] IHttpContextAccessor http, CancellationToken ct) =>
        service.GetAsync(CurrentUser.Id(http), CurrentUser.Role(http), id, ct);

    [Authorize(Policy = "operation:LoyaltyCards.GetByCode")]
    public Task<LoyaltyCardResult> LoyaltyCardReadByCode(string code, [Service] LoyaltyCardService service,
        [Service] IHttpContextAccessor http, CancellationToken ct) =>
        service.GetByCodeAsync(CurrentUser.Id(http), CurrentUser.Role(http), code, ct);
    [Authorize]
    public async Task<PortalCoordinates?> AddressCoordinates(string address, [Service] VietMapProvider provider, CancellationToken ct)
    {
        var term = address.Trim();
        if (term.Length is < 1 or > 1000)
            throw new GraphQLException("Invalid address.");
        var result = await provider.SearchAddressAsync(term, ct);
        return result is null ? null : new(result.Latitude, result.Longitude);
    }

    [Authorize]
    public Task<string> CoordinateAddress(decimal lat, decimal lng, [Service] VietMapProvider provider, CancellationToken ct)
    {
        if (lat is < -90 or > 90 || lng is < -180 or > 180)
            throw new GraphQLException("Invalid coordinates.");
        return provider.ReverseAddressAsync(lat, lng, ct);
    }
}

public sealed record PortalCoordinates(decimal Lat, decimal Lng);
