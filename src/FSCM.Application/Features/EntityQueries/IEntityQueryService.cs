using FSCM.Application.Features.Identity;
using FSCM.Domain.Entities;

namespace FSCM.Application.Features.EntityQueries;

/// <summary>
/// Provides composable, read-only entity queries without exposing a persistence
/// implementation to the API layer.
/// </summary>
public interface IEntityQueryService
{
    /// <summary>Scope and grants are applied first, then a unique primary-key ordering for paging.
    /// Callers supplying an explicit sort may disable the default ordering.</summary>
    IQueryable<TEntity> Query<TEntity>(EntityQueryAccess access, bool orderByPrimaryKey = true) where TEntity : class;

    IQueryable<SalesOrder> SearchOrders(EntityQueryAccess access, string? search, string? fulfillmentStatus,
        bool orderByPrimaryKey = true)
    {
        var orders = Query<SalesOrder>(access, orderByPrimaryKey);
        var term = search?.Trim().ToLowerInvariant();
        if (!string.IsNullOrEmpty(fulfillmentStatus)) orders = orders.Where(x => x.Status == fulfillmentStatus);
        return string.IsNullOrEmpty(term) ? orders : orders.Where(order => order.OrderCode.ToLower().Contains(term)
            || order.RetailerCodeSnapshot.ToLower().Contains(term) || order.RetailerNameSnapshot.ToLower().Contains(term));
    }

    IQueryable<Retailer> SearchRetailers(EntityQueryAccess access, string? search, bool orderByPrimaryKey = true) =>
        RetailerSearch.Apply(Query<Retailer>(access, orderByPrimaryKey), Query<UserAccount>(access), search);

    IQueryable<Promotion> SearchPromotions(EntityQueryAccess access, string? search, bool orderByPrimaryKey = true)
    {
        var promotions = Query<Promotion>(access, orderByPrimaryKey);
        if (string.IsNullOrWhiteSpace(search)) return promotions;
        var term = search.Trim().ToLowerInvariant();
        return promotions.Where(promotion => promotion.Code.ToLower().Contains(term)
            || promotion.Name.ToLower().Contains(term));
    }
}

public sealed record EntityQueryAccess(Guid UserId, string Role, IdentityScope Scope,
    IReadOnlyCollection<string>? Permissions = null);
