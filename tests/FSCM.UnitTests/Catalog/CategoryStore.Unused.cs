using FSCM.Application.Features.Catalog;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.Catalog;

internal sealed partial class CategoryStoreSpy
{
    public Task<IReadOnlyCollection<ProductCategory>> ListCategoriesAsync(
        bool includeInactive,
        CancellationToken cancellationToken) => throw new InvalidOperationException("Category targets must not call ListCategoriesAsync.");
}
