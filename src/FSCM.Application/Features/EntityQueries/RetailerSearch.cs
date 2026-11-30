using FSCM.Domain.Entities;

namespace FSCM.Application.Features.EntityQueries;

public static class RetailerSearch
{
    public static IQueryable<Retailer> Apply(IQueryable<Retailer> retailers,
        IQueryable<RetailerDeclarationContact> contacts, string? search)
    {
        if (string.IsNullOrWhiteSpace(search)) return retailers;
        var term = search.Trim().ToLowerInvariant();
        var matchingContacts = contacts.Where(contact => contact.Phone.Contains(term))
            .Select(contact => contact.RetailerId);
        return retailers.Where(retailer => retailer.Code.ToLower().Contains(term)
            || retailer.Name.ToLower().Contains(term)
            || (retailer.Address != null && retailer.Address.ToLower().Contains(term))
            || matchingContacts.Contains(retailer.Id));
    }
}
