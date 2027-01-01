using FSCM.Application.Features.Territory;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.Territory;

internal sealed partial class AssignmentStoreSpy
{
    public Task<IReadOnlyCollection<Region>> ListRegionsAsync(bool includeInactive, CancellationToken cancellationToken) => throw new InvalidOperationException("Assignment targets must not call ListRegionsAsync.");
    public Task<IReadOnlyCollection<SalesGroupView>> ListSalesGroupsAsync(Guid? regionId, bool includeInactive, CancellationToken cancellationToken) => throw new InvalidOperationException("Assignment targets must not call ListSalesGroupsAsync.");
}
