using FSCM.Application.Features.WarehouseConfiguration;
using FSCM.Domain.Entities;
using static FSCM.UnitTests.WarehouseConfiguration.WarehouseFixture;
namespace FSCM.UnitTests.WarehouseConfiguration;

internal static class WarehouseTransitReadFixture
{
    internal static readonly Guid RuleId = Guid.Parse("b9000000-0000-0000-0000-000000000060");
    internal static readonly Guid OldId = Guid.Parse("b9000000-0000-0000-0000-000000000061");
    internal static WarehouseFixture Create()
    {
        var f = new WarehouseFixture(); f.Store.TransitRules.Add(new() { Id = RuleId, WarehouseId = Id, MinDistanceMeters = 0, MaxDistanceMeters = 1000, HandlingMinutes = 5, TransitMinutes = 10, EstimatedTransportCost = 50, MaxServingDistanceMeters = 2000, Version = 2, IsActive = true, EffectiveFrom = Now.AddDays(-1), CreatedAt = Now.AddDays(-1), UpdatedAt = Now.AddDays(-1) });
        f.Store.TransitRules.Add(new() { Id = OldId, WarehouseId = Id, MinDistanceMeters = 0, MaxDistanceMeters = 1000, HandlingMinutes = 5, TransitMinutes = 10, EstimatedTransportCost = 50, MaxServingDistanceMeters = 2000, Version = 1, IsActive = false, EffectiveFrom = Now.AddDays(-2), EffectiveTo = Now.AddDays(-1), CreatedAt = Now.AddDays(-2), UpdatedAt = Now.AddDays(-1) }); return f;
    }
    internal static void Active(TransitTimeRuleResult result) => Assert.Equal(new TransitTimeRuleResult(RuleId, Id, 0, 1000, 5, 10, 50, 2000, 2, Now.AddDays(-1), null, true, Now.AddDays(-1), Now.AddDays(-1)), result);
}

// Partial: seven warehouse validation, history/filter and provider failure cases.
[Trait("ProductionMethod", "WarehouseConfigurationService.ListTransitRulesAsync(Guid warehouseId, bool includeInactive, CancellationToken cancellationToken)")]
public sealed class WarehouseTransitListTests
{
    private static Task<IReadOnlyCollection<TransitTimeRuleResult>> Read(WarehouseFixture f, bool inactive = false) => f.Service.ListTransitRulesAsync(Id, inactive, f.Token);
    [Fact, Trait("CaseId", "WAREHOUSE-TRANSIT-LIST-01"), Trait("Classification", "N")]
    public async Task Active_rules_are_mapped_after_warehouse_validation()
    {
        using var f = WarehouseTransitReadFixture.Create(); WarehouseTransitReadFixture.Active(Assert.Single(await Read(f))); f.NoWrites();
    }

    [Fact, Trait("CaseId", "WAREHOUSE-TRANSIT-LIST-02"), Trait("Classification", "N")]
    public async Task Include_inactive_preserves_the_closed_rule_history()
    {
        using var f = WarehouseTransitReadFixture.Create(); var results = (await Read(f, true)).ToArray(); Assert.Equal(2, results.Length); WarehouseTransitReadFixture.Active(results[0]); Assert.Equal(WarehouseTransitReadFixture.OldId, results[1].Id); Assert.False(results[1].IsActive); Assert.Equal(1, results[1].Version); Assert.Equal(Now.AddDays(-1), results[1].EffectiveTo); f.NoWrites();
    }

    [Fact, Trait("CaseId", "WAREHOUSE-TRANSIT-LIST-03"), Trait("Classification", "N")]
    public async Task Inactive_warehouse_can_still_have_its_transit_rules_read()
    {
        using var f = WarehouseTransitReadFixture.Create(); f.Row.IsActive = false; WarehouseTransitReadFixture.Active(Assert.Single(await Read(f))); f.NoWrites();
    }

    [Fact, Trait("CaseId", "WAREHOUSE-TRANSIT-LIST-04"), Trait("Classification", "A")]
    public async Task Unknown_warehouse_stops_before_rule_lookup()
    {
        using var f = WarehouseTransitReadFixture.Create(); f.Store.Warehouses.Clear(); await f.Error(() => Read(f), "not_found", "Warehouse was not found."); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "ListTransitRulesAsync");
    }

    [Fact, Trait("CaseId", "WAREHOUSE-TRANSIT-LIST-05"), Trait("Classification", "A")]
    public async Task Warehouse_lookup_failure_is_propagated()
    {
        using var f = WarehouseTransitReadFixture.Create(); var error = new IOException("warehouse unavailable"); f.Store.FailingMethod = "FindWarehouseAsync"; f.Store.Failure = error; Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => Read(f))); f.NoWrites();
    }

    [Fact, Trait("CaseId", "WAREHOUSE-TRANSIT-LIST-06"), Trait("Classification", "A")]
    public async Task Transit_rule_lookup_failure_is_propagated()
    {
        using var f = WarehouseTransitReadFixture.Create(); var error = new IOException("transit rules unavailable"); f.Store.FailingMethod = "ListTransitRulesAsync"; f.Store.Failure = error; Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => Read(f))); f.NoWrites();
    }

    [Fact, Trait("CaseId", "WAREHOUSE-TRANSIT-LIST-07"), Trait("Classification", "B")]
    public async Task Warehouse_without_rules_returns_an_empty_collection()
    {
        using var f = WarehouseTransitReadFixture.Create(); f.Store.TransitRules.Clear(); Assert.Empty(await Read(f)); f.NoWrites();
    }

}

// Partial: six grouping, distinct-id, empty-data and provider failure cases.
[Trait("ProductionMethod", "WarehouseConfigurationService.ListTransitRulesByWarehouseIdsAsync(IReadOnlyCollection<Guid> warehouseIds, CancellationToken cancellationToken)")]
public sealed class WarehouseTransitBatchReadTests
{
    private static Task<Dictionary<Guid, TransitTimeRuleResult[]>> Read(WarehouseFixture f, IReadOnlyCollection<Guid>? ids = null) => f.Service.ListTransitRulesByWarehouseIdsAsync(ids ?? [Id], f.Token);
    [Fact, Trait("CaseId", "WAREHOUSE-TRANSIT-BATCH-READ-01"), Trait("Classification", "N")]
    public async Task Batch_read_groups_active_rules_by_warehouse()
    {
        using var f = WarehouseTransitReadFixture.Create(); var result = await Read(f); WarehouseTransitReadFixture.Active(Assert.Single(result[Id])); Assert.Single(result); f.NoWrites();
    }

    [Fact, Trait("CaseId", "WAREHOUSE-TRANSIT-BATCH-READ-02"), Trait("Classification", "N")]
    public async Task Different_warehouses_receive_only_their_own_rules()
    {
        using var f = WarehouseTransitReadFixture.Create(); var other = Guid.Parse("b9000000-0000-0000-0000-000000000062"); f.Store.Warehouses.Add(new() { Id = other, RegionId = RegionId, Code = "WH-OTHER", Name = "Other", IsActive = true }); f.Store.TransitRules.Add(new() { Id = Guid.Parse("b9000000-0000-0000-0000-000000000063"), WarehouseId = other, MinDistanceMeters = 1001, MaxDistanceMeters = 2000, HandlingMinutes = 10, TransitMinutes = 20, EstimatedTransportCost = 100, MaxServingDistanceMeters = 3000, Version = 1, IsActive = true, EffectiveFrom = Now.AddDays(-1), CreatedAt = Now.AddDays(-1), UpdatedAt = Now.AddDays(-1) }); var result = await Read(f, [other, Id]); Assert.Equal(2, result.Count); WarehouseTransitReadFixture.Active(Assert.Single(result[Id])); var row = Assert.Single(result[other]); Assert.Equal(other, row.WarehouseId); Assert.Equal(1001, row.MinDistanceMeters); Assert.Equal(20, row.TransitMinutes); f.NoWrites();
    }

    [Fact, Trait("CaseId", "WAREHOUSE-TRANSIT-BATCH-READ-03"), Trait("Classification", "N")]
    public async Task Duplicate_input_ids_are_removed_before_the_store_query()
    {
        using var f = WarehouseTransitReadFixture.Create(); var result = await Read(f, [Id, Id]); WarehouseTransitReadFixture.Active(Assert.Single(result[Id])); var call = Assert.Single(f.Store.Calls); var args = Assert.IsType<(IReadOnlyCollection<Guid>, bool)>(call.Argument); Assert.Equal(new[] { Id }, args.Item1); Assert.False(args.Item2); f.NoWrites();
    }

    [Fact, Trait("CaseId", "WAREHOUSE-TRANSIT-BATCH-READ-04"), Trait("Classification", "A")]
    public async Task Provider_failure_is_propagated_without_partial_output()
    {
        using var f = WarehouseTransitReadFixture.Create(); var error = new IOException("transit batch unavailable"); f.Store.FailingMethod = "ListTransitRulesAsync"; f.Store.Failure = error; Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => Read(f))); f.NoWrites();
    }

    [Fact, Trait("CaseId", "WAREHOUSE-TRANSIT-BATCH-READ-05"), Trait("Classification", "B")]
    public async Task Empty_ids_are_forwarded_and_return_an_empty_dictionary()
    {
        using var f = WarehouseTransitReadFixture.Create(); Assert.Empty(await Read(f, [])); var args = Assert.IsType<(IReadOnlyCollection<Guid>, bool)>(Assert.Single(f.Store.Calls).Argument); Assert.Empty(args.Item1); Assert.False(args.Item2); f.NoWrites();
    }

    [Fact, Trait("CaseId", "WAREHOUSE-TRANSIT-BATCH-READ-06"), Trait("Classification", "B")]
    public async Task Requested_warehouse_without_active_rules_has_no_dictionary_entry()
    {
        using var f = WarehouseTransitReadFixture.Create(); f.Store.TransitRules[0].IsActive = false; f.Store.TransitRules[0].EffectiveTo = Now; Assert.Empty(await Read(f)); f.NoWrites();
    }

}
