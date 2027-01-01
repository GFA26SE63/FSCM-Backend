using FSCM.Application.Features.WarehouseConfiguration;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.WarehouseConfiguration;

// Only configuration reads are allowed. Any unrelated read or mutation fails immediately.
internal sealed class ConfigurationReadStore : IWarehouseConfigurationStore
{
    internal Dictionary<string, string> Values { get; } = new(StringComparer.Ordinal);
    internal List<(string Key, CancellationToken Token)> Calls { get; } = [];
    internal Exception? Failure { get; init; }
    internal int FailAtCall { get; init; } = 1;

    public Task<SystemConfiguration?> FindCurrentConfigurationAsync(string key, CancellationToken cancellationToken)
    {
        Calls.Add((key, cancellationToken));
        if (Failure is not null && Calls.Count == FailAtCall) throw Failure;
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult<SystemConfiguration?>(Values.TryGetValue(key, out var json)
            ? new SystemConfiguration { ConfigKey = key, ConfigValue = json, IsActive = true }
            : null);
    }

    public Task<Region?> FindRegionAsync(Guid regionId, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("Unexpected store operation: FindRegionAsync.");
    public Task<IReadOnlyCollection<WarehouseView>> ListWarehousesAsync(bool includeInactive, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("Unexpected store operation: ListWarehousesAsync.");
    public Task<WarehouseView?> FindWarehouseViewAsync(Guid warehouseId, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("Unexpected store operation: FindWarehouseViewAsync.");
    public Task<Warehouse?> FindWarehouseAsync(Guid warehouseId, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("Unexpected store operation: FindWarehouseAsync.");
    public Task<Warehouse?> FindWarehouseByCodeAsync(string code, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("Unexpected store operation: FindWarehouseByCodeAsync.");
    public Task<MapLocation?> FindWarehouseLocationAsync(Guid warehouseId, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("Unexpected store operation: FindWarehouseLocationAsync.");
    public Task<IReadOnlyCollection<WarehouseKeeperView>> ListActiveWarehouseKeepersAsync(
        IReadOnlyCollection<Guid> warehouseIds, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("Unexpected store operation: ListActiveWarehouseKeepersAsync.");
    public void AddWarehouse(Warehouse warehouse) =>
        throw new InvalidOperationException("Unexpected store operation: AddWarehouse.");
    public void AddLocation(MapLocation location) =>
        throw new InvalidOperationException("Unexpected store operation: AddLocation.");
    public Task<IReadOnlyCollection<TransitTimeRule>> ListTransitRulesAsync(Guid warehouseId, bool includeInactive, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("Unexpected store operation: ListTransitRulesAsync.");
    public Task<IReadOnlyCollection<TransitTimeRule>> ListTransitRulesAsync(
        IReadOnlyCollection<Guid> warehouseIds, bool includeInactive, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("Unexpected store operation: ListTransitRulesAsync.");
    public void AddTransitRules(IEnumerable<TransitTimeRule> rules) =>
        throw new InvalidOperationException("Unexpected store operation: AddTransitRules.");
    public Task<IReadOnlyCollection<MlorView>> ListMlorAsync(
        Guid? retailerId, Guid? productCategoryId, Guid? productId,
        bool includeInactive, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("Unexpected store operation: ListMlorAsync.");
    public Task<RetailerProductMlor?> FindActiveMlorAsync(
        Guid retailerId, Guid? productCategoryId, Guid? productId, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("Unexpected store operation: FindActiveMlorAsync.");
    public Task<RetailerProductMlor?> FindMlorAsync(Guid mlorId, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("Unexpected store operation: FindMlorAsync.");
    public Task<Retailer?> FindRetailerAsync(Guid retailerId, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("Unexpected store operation: FindRetailerAsync.");
    public Task<Product?> FindProductAsync(Guid productId, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("Unexpected store operation: FindProductAsync.");
    public Task<ProductCategory?> FindCategoryAsync(Guid categoryId, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("Unexpected store operation: FindCategoryAsync.");
    public void AddMlor(RetailerProductMlor mlor) =>
        throw new InvalidOperationException("Unexpected store operation: AddMlor.");
    public void AddAuditLog(AuditLog auditLog) =>
        throw new InvalidOperationException("Unexpected store operation: AddAuditLog.");
    public Task<IReadOnlyCollection<SystemConfiguration>> ListCurrentConfigurationsAsync(CancellationToken cancellationToken) =>
        throw new InvalidOperationException("Unexpected store operation: ListCurrentConfigurationsAsync.");
    public Task<IReadOnlyCollection<SystemConfiguration>> ListConfigurationHistoryAsync(string key, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("Unexpected store operation: ListConfigurationHistoryAsync.");
    public void AddConfiguration(SystemConfiguration configuration) =>
        throw new InvalidOperationException("Unexpected store operation: AddConfiguration.");
    public Task SaveChangesAsync(CancellationToken cancellationToken) =>
        throw new InvalidOperationException("Unexpected store operation: SaveChangesAsync.");
}
