using FSCM.Domain.Entities;

namespace FSCM.UnitTests.WarehouseConfiguration;

internal sealed partial class WarehouseCaseStore
{
    internal List<SystemConfiguration> Configurations { get; } = [];
    internal List<SystemConfiguration> AddedConfigurations { get; } = [];
    internal string? ConfigurationFailureKey;
    public Task<SystemConfiguration?> FindCurrentConfigurationAsync(string key, CancellationToken ct)
    { Call(nameof(FindCurrentConfigurationAsync), key, ct); return Task.FromResult(Configurations.SingleOrDefault(c => c.ConfigKey == key && c.IsActive)); }
    public Task<IReadOnlyCollection<SystemConfiguration>> ListCurrentConfigurationsAsync(CancellationToken ct)
    { Call(nameof(ListCurrentConfigurationsAsync), null, ct); return Task.FromResult<IReadOnlyCollection<SystemConfiguration>>(Configurations.Where(c => c.IsActive).OrderBy(c => c.ConfigKey).ToArray()); }
    public Task<IReadOnlyCollection<SystemConfiguration>> ListConfigurationHistoryAsync(string key, CancellationToken ct)
    {
        Call(nameof(ListConfigurationHistoryAsync), key, ct);
        if (key == ConfigurationFailureKey) throw Failure ?? new IOException("configuration history unavailable");
        return Task.FromResult<IReadOnlyCollection<SystemConfiguration>>(Configurations.Where(c => c.ConfigKey == key).OrderByDescending(c => c.Version).ToArray());
    }
    public void AddConfiguration(SystemConfiguration row) { Configurations.Add(row); AddedConfigurations.Add(row); }
}
