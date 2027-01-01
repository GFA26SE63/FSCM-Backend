using FSCM.Application.Features.DeliveryEta;
namespace FSCM.UnitTests.DeliveryEta;

// Guards complement normal estimates through a real transit service backed by controlled tables.
[Trait("ProductionMethod", "DeliveryEtaService.EstimateAsync(EtaRequest request, CancellationToken cancellationToken)")]
public sealed class EtaEstimateGuardTests
{
    private static async Task Error(EtaCaseFixture f, string code, string message, string[] calls, bool refresh = false)
    {
        var error = await Assert.ThrowsAsync<DeliveryEtaOperationException>(() => f.Service.EstimateAsync(f.Request, f.Token));
        Assert.Equal(code, error.Code); Assert.Equal(message, error.Message); Assert.Equal(refresh, error.CanRefreshDistance); Assert.Equal(calls, f.Store.Calls); f.Tokens();
    }
    [Fact, Trait("CaseId", "ETA-ESTIMATE-01"), Trait("Classification", "A")]
    public async Task Null_request_is_rejected_before_any_dependency_read()
    { using var f = new EtaCaseFixture(); var error = await Assert.ThrowsAsync<ArgumentNullException>(() => f.Service.EstimateAsync(null!, f.Token)); Assert.Equal("request", error.ParamName); Assert.Empty(f.Store.Calls); }
    [Fact, Trait("CaseId", "ETA-ESTIMATE-02"), Trait("Classification", "A")]
    public async Task Missing_cached_distance_stops_before_location_reads()
    { using var f = new EtaCaseFixture(); f.Store.Distance = null; await Error(f, "not_found", "No cached distance exists for this warehouse and Retailer.", ["Schedule", "Distance"], true); }
    [Fact, Trait("CaseId", "ETA-ESTIMATE-03"), Trait("Classification", "A")]
    public async Task Expired_cached_route_requires_refresh()
    { using var f = new EtaCaseFixture(); f.Store.Distance!.ExpiresAt = EtaCaseFixture.Now.AddDays(-1); await Error(f, "conflict", "The cached route has expired and must be refreshed.", ["Schedule", "Distance"], true); }
    [Fact, Trait("CaseId", "ETA-ESTIMATE-04"), Trait("Classification", "B")]
    public async Task Route_expiring_exactly_now_is_already_stale()
    { using var f = new EtaCaseFixture(); f.Store.Distance!.ExpiresAt = EtaCaseFixture.Now; await Error(f, "conflict", "The cached route has expired and must be refreshed.", ["Schedule", "Distance"], true); }
    [Fact, Trait("CaseId", "ETA-ESTIMATE-05"), Trait("Classification", "A")]
    public async Task Missing_warehouse_location_stops_before_retailer_lookup()
    { using var f = new EtaCaseFixture(); f.Store.WarehouseLocation = null; await Error(f, "not_found", "No warehouse location is registered.", ["Schedule", "Distance", "warehouse"]); }
    [Fact, Trait("CaseId", "ETA-ESTIMATE-06"), Trait("Classification", "A")]
    public async Task Changed_warehouse_coordinates_invalidate_the_cached_route()
    { using var f = new EtaCaseFixture(); f.Store.WarehouseLocation!.Version = 3; await Error(f, "conflict", "The cached distance is stale because the warehouse location has changed.", ["Schedule", "Distance", "warehouse"], true); }
    [Fact, Trait("CaseId", "ETA-ESTIMATE-07"), Trait("Classification", "A")]
    public async Task Missing_retailer_location_is_reported_after_current_warehouse_check()
    { using var f = new EtaCaseFixture(); f.Store.RetailerLocation = null; await Error(f, "not_found", "No retailer location is registered.", ["Schedule", "Distance", "warehouse", "retailer"]); }
    [Fact, Trait("CaseId", "ETA-ESTIMATE-08"), Trait("Classification", "A")]
    public async Task Changed_retailer_coordinates_invalidate_the_cached_route()
    { using var f = new EtaCaseFixture(); f.Store.RetailerLocation!.Version = 4; await Error(f, "conflict", "The cached distance is stale because the retailer location has changed.", ["Schedule", "Distance", "warehouse", "retailer"], true); }
}
