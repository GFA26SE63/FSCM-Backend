using System.Text.Json;
using FSCM.Application.Features.DeliveryEta;
using FSCM.Application.Features.TransitTables;
using FSCM.Domain.Entities;
namespace FSCM.UnitTests.DeliveryEta;

internal sealed class EtaCaseFixture : IDisposable
{
    internal static readonly DateTimeOffset Now = new(2027, 1, 31, 18, 0, 0, TimeSpan.Zero);
    internal static readonly Guid Warehouse = Guid.Parse("c1000000-0000-0000-0000-000000000001");
    internal static readonly Guid Retailer = Guid.Parse("c1000000-0000-0000-0000-000000000002");
    private readonly CancellationTokenSource cancellation = new();
    internal CancellationToken Token => cancellation.Token;
    internal EtaStore Store { get; } = new();
    internal FSCM.UnitTests.TransitTables.TransitStoreSpy Transit { get; set; } = new();
    internal DeliveryEtaService WithClock(TimeProvider clock) => new(Store, new TransitTableService(Transit, clock), clock);
    internal DeliveryEtaService Service => WithClock(new Clock());
    internal EtaRequest Request => new(Warehouse, Retailer);
    internal EtaCaseFixture() { Configure(); }
    internal void Configure(string zone = "Asia/Ho_Chi_Minh", int preparation = 240, int buffer = 60, string[]? slots = null)
        => Store.Config = new SystemConfiguration { ConfigKey = "eta.schedule", Version = 7, IsActive = true,
            ConfigValue = JsonSerializer.Serialize(new { timeZone = zone, preparationMinutes = preparation, bufferMinutes = buffer, dispatchSlotsLocalTime = slots ?? ["12:00", "06:00"] }) };
    internal void Schedule(AllocationScheduleResult result, DateOnly? date = null, int preparation = 240, int buffer = 60)
    {
        var day = date ?? new DateOnly(2027, 2, 1); Assert.Equal(day, result.BusinessDate); Assert.Equal("Asia/Ho_Chi_Minh", result.TimeZone); Assert.Equal(7, result.ScheduleVersion);
        Assert.Equal(preparation, result.PreparationMinutes); Assert.Equal(buffer, result.BufferMinutes); Assert.Equal(new[] { new TimeOnly(6, 0), new TimeOnly(12, 0) }, result.DispatchSlotsLocalTime);
        Assert.Collection(result.Milestones,
            first => { Assert.Equal("dispatch_slot_1", first.Key); Assert.Equal("Chuyến xuất kho 1", first.Label); Assert.Equal(new TimeOnly(6, 0), first.LocalTime); Assert.Equal(new DateTimeOffset(day.Year, day.Month, day.Day, 6, 0, 0, TimeSpan.FromHours(7)), first.At); Assert.False(first.IsAdvisory); },
            second => { Assert.Equal("dispatch_slot_2", second.Key); Assert.Equal("Chuyến xuất kho 2", second.Label); Assert.Equal(new TimeOnly(12, 0), second.LocalTime); Assert.Equal(new DateTimeOffset(day.Year, day.Month, day.Day, 12, 0, 0, TimeSpan.FromHours(7)), second.At); Assert.False(second.IsAdvisory); });
        Assert.Equal("Schedule", Assert.Single(Store.Calls)); Tokens();
    }
    internal async Task InvalidSchedule(string code, string message, bool prefix = false)
    {
        var error = await Assert.ThrowsAsync<DeliveryEtaOperationException>(() => Service.GetScheduleAsync(null, Token));
        Assert.Equal(code, error.Code); if (prefix) Assert.StartsWith(message, error.Message); else Assert.Equal(message, error.Message);
        Assert.Equal("Schedule", Assert.Single(Store.Calls)); Tokens();
    }
    internal void Tokens() => Assert.All(Store.Tokens, token => Assert.Equal(Token, token));
    public void Dispose() => cancellation.Dispose();
    private sealed class Clock : TimeProvider { public override DateTimeOffset GetUtcNow() => Now; }
    internal sealed class EtaStore : IDeliveryEtaStore
    {
        internal SystemConfiguration? Config;
        internal MapDistanceCache? Distance = new() { Id = Guid.Parse("c1000000-0000-0000-0000-000000000003"), WarehouseId = Warehouse, RetailerId = Retailer,
            OriginLocationId = Guid.Parse("c1000000-0000-0000-0000-000000000004"), DestinationLocationId = Guid.Parse("c1000000-0000-0000-0000-000000000005"),
            OriginLocationVersion = 2, DestinationLocationVersion = 3, CalculatedAt = Now.AddDays(-1), ExpiresAt = Now.AddDays(1), DistanceMeters = 1000, Version = 4, IsActive = true, Provider = "VietMap", ProviderStatus = "OK" };
        internal MapLocation? WarehouseLocation = new() { Id = Guid.Parse("c1000000-0000-0000-0000-000000000004"), WarehouseId = Warehouse, Version = 2, Latitude = 10.8m, Longitude = 106.6m };
        internal MapLocation? RetailerLocation = new() { Id = Guid.Parse("c1000000-0000-0000-0000-000000000005"), RetailerId = Retailer, Version = 3, Latitude = 10.81m, Longitude = 106.61m };
        internal List<string> Calls { get; } = [];
        internal List<CancellationToken> Tokens { get; } = [];
        public Task<SystemConfiguration?> FindScheduleConfigurationAsync(CancellationToken ct)
        { Calls.Add("Schedule"); Tokens.Add(ct); return Task.FromResult(Config); }
        public Task<MapDistanceCache?> FindDistanceAsync(Guid warehouse, Guid retailer, CancellationToken ct)
        { Assert.Equal(Warehouse, warehouse); Assert.Equal(Retailer, retailer); Calls.Add("Distance"); Tokens.Add(ct); return Task.FromResult(Distance); }
        public Task<MapLocation?> FindLocationAsync(string type, Guid id, CancellationToken ct)
        { Assert.Equal(type == "warehouse" ? Warehouse : Retailer, id); Calls.Add(type); Tokens.Add(ct); return Task.FromResult(type == "warehouse" ? WarehouseLocation : RetailerLocation); }
    }
    // No transit lookup is executed: a sealed collaborator cannot be substituted for successful estimates.
    private sealed class UnusedTransitStore : ITransitTableStore
    {
        public Task<TransitTableView?> FindCurrentAsync(CancellationToken ct) => throw new InvalidOperationException("Unexpected transit call");
        public Task<TransitTableView?> FindByVersionAsync(int version, CancellationToken ct) => throw new InvalidOperationException("Unexpected transit call");
        public Task<TransitTableView?> FindEffectiveAtAsync(DateTimeOffset at, CancellationToken ct) => throw new InvalidOperationException("Unexpected transit call");
        public Task<IReadOnlyCollection<TransitTableView>> ListAsync(CancellationToken ct) => throw new InvalidOperationException("Unexpected transit call");
        public Task<TransitTable?> FindCurrentForUpdateAsync(CancellationToken ct) => throw new InvalidOperationException("Unexpected transit call");
        public Task<int> MaxVersionAsync(CancellationToken ct) => throw new InvalidOperationException("Unexpected transit call");
        public void AddTable(TransitTable table) => throw new InvalidOperationException("Unexpected transit call");
        public void AddBands(IEnumerable<TransitTableBand> bands) => throw new InvalidOperationException("Unexpected transit call");
        public void AddAuditLog(AuditLog audit) => throw new InvalidOperationException("Unexpected transit call");
        public Task SaveChangesAsync(CancellationToken ct) => throw new InvalidOperationException("Unexpected transit call");
    }
}
