using FSCM.Application.Features.WarehouseConfiguration;
using FSCM.Domain.Entities;
using static FSCM.UnitTests.WarehouseConfiguration.WarehouseFixture;
namespace FSCM.UnitTests.WarehouseConfiguration;

[Trait("ProductionMethod", "WarehouseConfigurationService.ReplaceTransitRulesAsync(Guid warehouseId, IReadOnlyCollection<TransitTimeRuleData> definitions, CancellationToken cancellationToken)")]
public sealed class WarehouseTransitReplacementTests
{
    private static WarehouseFixture Seed()
    {
        var f = new WarehouseFixture(); f.Store.TransitRules.Add(new() { Id = Guid.Parse("b9000000-0000-0000-0000-000000000010"), WarehouseId = Id, MinDistanceMeters = 0, MaxDistanceMeters = 1000, HandlingMinutes = 5, TransitMinutes = 10, EstimatedTransportCost = 50, MaxServingDistanceMeters = 2000, Version = 2, IsActive = true, EffectiveFrom = Now.AddDays(-1), CreatedAt = Now.AddDays(-1), UpdatedAt = Now.AddDays(-1) }); return f;
    }
    private static Task<IReadOnlyCollection<TransitTimeRuleResult>> Replace(WarehouseFixture f, IReadOnlyCollection<TransitTimeRuleData>? input = null)
        => f.Service.ReplaceTransitRulesAsync(Id, input ?? [new(0, 2000, 10, 20, 100, 3000)], f.Token);
    private static void NewVersion(WarehouseFixture f, IReadOnlyCollection<TransitTimeRuleResult> result, int version = 3, int handling = 10)
    {
        var row = Assert.Single(f.Store.AddedTransitRules); Assert.NotEqual(Guid.Empty, row.Id); Assert.Equal(Id, row.WarehouseId); Assert.Equal(0, row.MinDistanceMeters); Assert.Equal(2000, row.MaxDistanceMeters); Assert.Equal(handling, row.HandlingMinutes); Assert.Equal(20, row.TransitMinutes); Assert.Equal(100m, row.EstimatedTransportCost); Assert.Equal(3000, row.MaxServingDistanceMeters); Assert.Equal(version, row.Version); Assert.True(row.IsActive); Assert.Equal(Now, row.EffectiveFrom); Assert.Null(row.EffectiveTo); Assert.Equal(Now, row.CreatedAt); Assert.Equal(Now, row.UpdatedAt);
        Assert.Equal(new TransitTimeRuleResult(row.Id, Id, 0, 2000, handling, 20, 100, 3000, version, Now, null, true, Now, Now), Assert.Single(result));
        var old = f.Store.TransitRules.Single(r => r.Id == Guid.Parse("b9000000-0000-0000-0000-000000000010")); Assert.False(old.IsActive); Assert.Equal(Now, old.EffectiveTo); Assert.Equal(Now, old.UpdatedAt); Assert.Equal(2, old.Version); Assert.Equal(1, f.Store.Saves); f.Tokens();
    }
    private static async Task Rejected(WarehouseFixture f, string message, IReadOnlyCollection<TransitTimeRuleData> input)
    { await f.Error(() => Replace(f, input), "validation_error", message); Assert.Empty(f.Store.AddedTransitRules); Assert.True(f.Store.TransitRules[0].IsActive); Assert.Null(f.Store.TransitRules[0].EffectiveTo); }
    [Fact, Trait("CaseId", "WAREHOUSE-TRANSIT-REPLACE-01"), Trait("Classification", "N")]
    public async Task New_definitions_close_the_previous_active_version()
    {
        using var f = Seed(); NewVersion(f, await Replace(f));
    }

    [Fact, Trait("CaseId", "WAREHOUSE-TRANSIT-REPLACE-02"), Trait("Classification", "N")]
    public async Task Identical_rules_are_returned_without_replacing_or_saving()
    {
        using var f = Seed(); var result = Assert.Single(await Replace(f, [new(0, 1000, 5, 10, 50, 2000)])); Assert.Equal(f.Store.TransitRules[0].Id, result.Id); Assert.Equal(2, result.Version); Assert.True(result.IsActive); Assert.Equal(Now.AddDays(-1), result.EffectiveFrom); Assert.Equal(0, f.Store.Saves); Assert.Empty(f.Store.AddedTransitRules); f.NoWrites();
    }

    [Fact, Trait("CaseId", "WAREHOUSE-TRANSIT-REPLACE-03"), Trait("Classification", "N")]
    public async Task Version_uses_the_highest_history_even_when_it_is_inactive()
    {
        using var f = Seed(); f.Store.TransitRules.Add(new() { Id = Guid.NewGuid(), WarehouseId = Id, MinDistanceMeters = 0, MaxDistanceMeters = 1000, HandlingMinutes = 5, TransitMinutes = 10, EstimatedTransportCost = 50, MaxServingDistanceMeters = 2000, Version = 8, IsActive = false, EffectiveFrom = Now.AddDays(-3), EffectiveTo = Now.AddDays(-2), CreatedAt = Now.AddDays(-3), UpdatedAt = Now.AddDays(-2) }); NewVersion(f, await Replace(f), 9);
    }

    [Fact, Trait("CaseId", "WAREHOUSE-TRANSIT-REPLACE-04"), Trait("Classification", "A")]
    public async Task Unknown_warehouse_cannot_receive_transit_rules()
    {
        using var f = Seed(); f.Store.Warehouses.Clear(); await f.Error(() => Replace(f), "not_found", "Warehouse was not found."); Assert.Empty(f.Store.AddedTransitRules);
    }

    [Fact, Trait("CaseId", "WAREHOUSE-TRANSIT-REPLACE-05"), Trait("Classification", "A")]
    public async Task Overlapping_distance_ranges_are_rejected()
    {
        using var f = Seed(); await Rejected(f, "Active transit-time distance ranges cannot overlap.", [new(0, 1000, 5, 10, 50, 2000), new(500, 1500, 5, 10, 50, 2000)]);
    }

    [Fact, Trait("CaseId", "WAREHOUSE-TRANSIT-REPLACE-06"), Trait("Classification", "A")]
    public async Task Serving_distance_cannot_be_shorter_than_its_range()
    {
        using var f = Seed(); await Rejected(f, "Transit-time ranges, durations, and serving distance must be positive and internally consistent.", [new(0, 2000, 5, 10, 50, 1999)]);
    }

    [Fact, Trait("CaseId", "WAREHOUSE-TRANSIT-REPLACE-07"), Trait("Classification", "A")]
    public async Task History_lookup_failure_is_propagated_before_deactivation()
    {
        using var f = Seed(); var error = new IOException("transit history unavailable"); f.Store.FailingMethod = "ListTransitRulesAsync"; f.Store.Failure = error; Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => Replace(f))); Assert.True(f.Store.TransitRules[0].IsActive); Assert.Empty(f.Store.AddedTransitRules); f.NoWrites();
    }

    [Fact, Trait("CaseId", "WAREHOUSE-TRANSIT-REPLACE-08"), Trait("Classification", "B")]
    public async Task Empty_rule_collection_is_rejected()
    {
        using var f = Seed(); await Rejected(f, "At least one transit-time rule is required.", []);
    }

    [Fact, Trait("CaseId", "WAREHOUSE-TRANSIT-REPLACE-09"), Trait("Classification", "B")]
    public async Task Ranges_touching_at_the_same_endpoint_are_considered_overlapping()
    {
        using var f = Seed(); await Rejected(f, "Active transit-time distance ranges cannot overlap.", [new(0, 1000, 5, 10, 50, 2000), new(1000, 1500, 5, 10, 50, 2000)]);
    }

    [Fact, Trait("CaseId", "WAREHOUSE-TRANSIT-REPLACE-10"), Trait("Classification", "B")]
    public async Task Zero_handling_minutes_is_accepted()
    {
        using var f = Seed(); NewVersion(f, await Replace(f, [new(0, 2000, 0, 20, 100, 3000)]), handling: 0);
    }

}
