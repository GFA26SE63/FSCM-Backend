using FSCM.Domain.Entities;

namespace FSCM.Application.Features.EntityQueries;

public static class RetailerSearch
{
    public static IQueryable<Retailer> Apply(IQueryable<Retailer> retailers,
        IQueryable<UserAccount> accounts, string? search)
    {
        if (string.IsNullOrWhiteSpace(search)) return retailers;
        var term = search.Trim().ToLowerInvariant();
        var matchingAccounts = accounts.Where(account => account.Phone != null && account.Phone.Contains(term))
            .Select(account => account.Id);
        return retailers.Where(retailer => retailer.Code.ToLower().Contains(term)
            || retailer.Name.ToLower().Contains(term)
            || (retailer.Address != null && retailer.Address.ToLower().Contains(term))
            || (retailer.UserAccountId.HasValue && matchingAccounts.Contains(retailer.UserAccountId.Value)));
    }
}
