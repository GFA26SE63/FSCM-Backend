using FSCM.Application.Features.TransitTables;
using static FSCM.UnitTests.TransitTables.TransitFixture;

namespace FSCM.UnitTests.TransitTables;

[Trait("ProductionMethod", "TransitTableService.PublishAsync(PublishTransitTableData data, Guid actorUserId, CancellationToken cancellationToken)")]
public sealed class TransitPublishTests
{
    [Fact, Trait("CaseId", "TRANSIT-PUBLISH-01"), Trait("Classification", "N")]
    public async Task First_publication_sorts_bands_and_persists_version_one_with_an_audit()
    {
        using var f = new TransitFixture(); f.Published(await f.Publish());
        Assert.Equal(new[] { "FindCurrentForUpdateAsync", "MaxVersionAsync", "SaveChangesAsync", "FindByVersionAsync" }, f.Store.Calls.Select(c => c.Method));
    }

    [Fact, Trait("CaseId", "TRANSIT-PUBLISH-02"), Trait("Classification", "N")]
    public async Task Later_publication_closes_existing_version_and_keeps_its_bands_unchanged()
    {
        using var f = new TransitFixture(); var old = f.Seed(); f.Published(await f.Publish(), version: 4, previous: old.Table);
        Assert.False(old.Table.IsActive); Assert.Equal(Scheduled, old.Table.EffectiveTo); Assert.Equal(Now, old.Table.UpdatedAt); Assert.Equal(Now.AddDays(-3), old.Table.EffectiveFrom); Assert.Equal(3, old.Table.Version);
        Assert.Equal(2, f.Store.Tables.Count); Assert.All(old.Bands, b => Assert.Equal(TableId, b.TransitTableId)); Assert.Equal(new[] { 100m, 200m }, old.Bands.Select(b => b.EstimatedCostAmount));
    }

    [Fact, Trait("CaseId", "TRANSIT-PUBLISH-03"), Trait("Classification", "A")]
    public async Task Overlapping_bands_are_rejected_before_any_store_query()
    {
        using var f = new TransitFixture(); var data = Input() with { Bands = [new(0, 1200, 10, 20, 100m), new(1000, 2000, 15, 40, 200m)] };
        await f.Error(() => f.Publish(data), "validation_error", "Distance bands must meet end to end: 1200 m then 1000 m."); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "TRANSIT-PUBLISH-04"), Trait("Classification", "A")]
    public async Task Gap_between_bands_is_rejected_before_any_store_query()
    {
        using var f = new TransitFixture(); var data = Input() with { Bands = [new(0, 800, 10, 20, 100m), new(1000, 2000, 15, 40, 200m)] };
        await f.Error(() => f.Publish(data), "validation_error", "Distance bands must meet end to end: 800 m then 1000 m."); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "TRANSIT-PUBLISH-05"), Trait("Classification", "A")]
    public async Task Nonzero_first_band_origin_is_rejected()
    {
        using var f = new TransitFixture(); await f.Error(() => f.Publish(Input() with { Bands = [new(1, 2000, 10, 20, 100m)] }), "validation_error", "The first distance band must start at 0 m."); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "TRANSIT-PUBLISH-06"), Trait("Classification", "A")]
    public async Task Bands_must_cover_the_entire_serving_radius()
    {
        using var f = new TransitFixture(); await f.Error(() => f.Publish(Input() with { Bands = [new(0, 1000, 10, 20, 100m)] }), "validation_error", "Distance bands must cover the whole serving distance."); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "TRANSIT-PUBLISH-07"), Trait("Classification", "A")]
    public async Task Effective_time_equal_to_current_version_is_rejected_without_closing_it()
    {
        using var f = new TransitFixture(); var old = f.Seed(from: Scheduled);
        await f.Error(() => f.Publish(), "conflict", "A new transit table must take effect after the current one."); Assert.True(old.Table.IsActive); Assert.Null(old.Table.EffectiveTo); Assert.Equal(Now.AddDays(-4), old.Table.UpdatedAt);
    }

    [Fact, Trait("CaseId", "TRANSIT-PUBLISH-08"), Trait("Classification", "B")]
    public async Task Exact_next_Vietnam_midnight_is_accepted_and_stored_in_UTC()
    {
        using var f = new TransitFixture(); var midnight = new DateTimeOffset(2027, 1, 12, 0, 0, 0, TimeSpan.FromHours(7));
        f.Published(await f.Publish(Input() with { EffectiveFrom = midnight }), effective: Tomorrow);
    }

    [Fact, Trait("CaseId", "TRANSIT-PUBLISH-09"), Trait("Classification", "B")]
    public async Task One_tick_before_next_Vietnam_midnight_does_not_load_or_close_current_version()
    {
        using var f = new TransitFixture(); var old = f.Seed();
        await f.Error(() => f.Publish(Input() with { EffectiveFrom = Tomorrow.AddTicks(-1) }), "validation_error", "A new transit table can take effect no earlier than tomorrow (Vietnam time).");
        Assert.Empty(f.Store.Calls); Assert.True(old.Table.IsActive); Assert.Null(old.Table.EffectiveTo); Assert.Equal(Now.AddDays(-4), old.Table.UpdatedAt);
    }

    [Fact, Trait("CaseId", "TRANSIT-PUBLISH-10"), Trait("Classification", "B")]
    public async Task Zero_bands_is_rejected_before_publishing()
    {
        using var f = new TransitFixture(); await f.Error(() => f.Publish(Input() with { Bands = [] }), "validation_error", "A transit table needs at least one distance band."); Assert.Empty(f.Store.Calls);
    }

}

[Trait("ProductionMethod", "TransitTableService.LookupAsync(int distanceMeters, DateTimeOffset? at, CancellationToken cancellationToken)")]
public sealed class TransitLookupTests
{
    [Fact, Trait("CaseId", "TRANSIT-LOOKUP-01"), Trait("Classification", "N")]
    public async Task Clock_based_lookup_keeps_effective_old_version_while_a_new_version_is_scheduled()
    {
        using var f = new TransitFixture(); f.Seed(to: Scheduled, active: false); f.Seed(FutureTableId, 4, from: Scheduled, firstTransit: 60);
        f.LookedUp(await f.Lookup(500), 500); Assert.Equal(Now, Assert.Single(f.Store.Calls).Argument);
    }

    [Fact, Trait("CaseId", "TRANSIT-LOOKUP-02"), Trait("Classification", "N")]
    public async Task Interior_of_the_second_band_projects_its_minutes_cost_and_range()
    {
        using var f = new TransitFixture(); f.Seed(); f.LookedUp(await f.Lookup(1500), 1500, min: 1000, max: 2000, handling: 15, transit: 40, total: 55, cost: 200m);
    }

    [Fact, Trait("CaseId", "TRANSIT-LOOKUP-03"), Trait("Classification", "N")]
    public async Task Explicit_historical_moment_selects_the_version_in_force_then()
    {
        using var f = new TransitFixture(); f.Seed(OldTableId, 2, from: Now.AddDays(-5), to: Now.AddDays(-3), active: false, firstTransit: 25); f.Seed();
        var moment = Now.AddDays(-4); f.LookedUp(await f.Lookup(500, moment), 500, transit: 25, total: 35, table: OldTableId, version: 2); Assert.Equal(moment, Assert.Single(f.Store.Calls).Argument);
    }

    [Fact, Trait("CaseId", "TRANSIT-LOOKUP-04"), Trait("Classification", "A")]
    public async Task Negative_distance_is_rejected_before_effective_version_lookup()
    {
        using var f = new TransitFixture(); await f.Error(() => f.Lookup(-1), "validation_error", "Distance cannot be negative."); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "TRANSIT-LOOKUP-05"), Trait("Classification", "A")]
    public async Task Missing_effective_table_returns_not_found_with_the_actual_clock_moment()
    {
        using var f = new TransitFixture(); await f.Error(() => f.Lookup(500), "not_found", "No transit table was in force at 2027-01-10T17:01:00.0000000+00:00."); Assert.Equal(Now, Assert.Single(f.Store.Calls).Argument);
    }

    [Fact, Trait("CaseId", "TRANSIT-LOOKUP-06"), Trait("Classification", "B")]
    public async Task Zero_distance_is_included_in_the_first_band()
    {
        using var f = new TransitFixture(); f.Seed(); f.LookedUp(await f.Lookup(0), 0);
    }

    [Fact, Trait("CaseId", "TRANSIT-LOOKUP-07"), Trait("Classification", "B")]
    public async Task Shared_distance_endpoint_belongs_to_the_following_band()
    {
        using var f = new TransitFixture(); f.Seed(); f.LookedUp(await f.Lookup(1000), 1000, min: 1000, max: 2000, handling: 15, transit: 40, total: 55, cost: 200m);
    }

    [Fact, Trait("CaseId", "TRANSIT-LOOKUP-08"), Trait("Classification", "B")]
    public async Task Serving_radius_equal_to_final_endpoint_is_included_in_the_last_band()
    {
        using var f = new TransitFixture(); f.Seed(); f.LookedUp(await f.Lookup(2000), 2000, min: 1000, max: 2000, handling: 15, transit: 40, total: 55, cost: 200m);
    }

    [Fact, Trait("CaseId", "TRANSIT-LOOKUP-09"), Trait("Classification", "B")]
    public async Task One_meter_after_the_final_endpoint_has_no_covering_band()
    {
        using var f = new TransitFixture(); f.Seed(); await f.Error(() => f.Lookup(2001), "not_found", "Transit table version 3 has no band covering 2001 m.");
    }

    [Fact, Trait("CaseId", "TRANSIT-LOOKUP-10"), Trait("Classification", "B")]
    public async Task Distance_beyond_serving_radius_can_still_resolve_when_bands_extend_further()
    {
        using var f = new TransitFixture(); var view = f.Seed(); view.Bands.Single(b => b.MinDistanceMeters == 1000).MaxDistanceMeters = 4000;
        f.LookedUp(await f.Lookup(2500), 2500, min: 1000, max: 4000, handling: 15, transit: 40, total: 55, cost: 200m, within: false);
    }

}
