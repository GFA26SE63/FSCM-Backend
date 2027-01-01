using FSCM.Application.Features.WarehouseConfiguration;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.WarehouseConfiguration;

internal sealed partial class WarehouseCaseStore
{
    internal List<TransitTimeRule> TransitRules { get; } = [];
    internal List<TransitTimeRule> AddedTransitRules { get; } = [];
    public Task<IReadOnlyCollection<TransitTimeRule>> ListTransitRulesAsync(Guid warehouseId, bool includeInactive, CancellationToken ct)
    { Call(nameof(ListTransitRulesAsync), (warehouseId, includeInactive), ct); return Task.FromResult<IReadOnlyCollection<TransitTimeRule>>(TransitRules.Where(r => r.WarehouseId == warehouseId && (includeInactive || r.IsActive)).OrderBy(r => r.MinDistanceMeters).ThenByDescending(r => r.CreatedAt).ToArray()); }
    public Task<IReadOnlyCollection<TransitTimeRule>> ListTransitRulesAsync(IReadOnlyCollection<Guid> warehouseIds, bool includeInactive, CancellationToken ct)
    { Call(nameof(ListTransitRulesAsync), (warehouseIds, includeInactive), ct); return Task.FromResult<IReadOnlyCollection<TransitTimeRule>>(TransitRules.Where(r => warehouseIds.Contains(r.WarehouseId) && (includeInactive || r.IsActive)).OrderBy(r => r.WarehouseId).ThenBy(r => r.MinDistanceMeters).ToArray()); }
    public void AddTransitRules(IEnumerable<TransitTimeRule> rules) { var rows = rules.ToArray(); TransitRules.AddRange(rows); AddedTransitRules.AddRange(rows); }
}
