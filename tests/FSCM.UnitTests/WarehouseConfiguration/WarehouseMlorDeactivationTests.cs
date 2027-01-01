using FSCM.Application.Features.WarehouseConfiguration;
using System.Text.Json;
using static FSCM.UnitTests.WarehouseConfiguration.WarehouseFixture;

namespace FSCM.UnitTests.WarehouseConfiguration;

// Partial: active/inactive, not-found and the two provider failure stages give five independent cases.
[Trait("ProductionMethod", "WarehouseConfigurationService.DeactivateMlorAsync(Guid mlorId, Guid updatedByUserId, CancellationToken cancellationToken)")]
public sealed class WarehouseMlorDeactivationTests
{
    private static Task Deactivate(WarehouseFixture f) => f.Service.DeactivateMlorAsync(WarehouseMlorFixture.RuleId, Actor, f.Token);

    [Fact, Trait("CaseId", "WAREHOUSE-MLOR-DEACTIVATE-01"), Trait("Classification", "N")]
    public async Task Active_rule_is_closed_and_audited_without_a_new_version()
    {
        using var f = WarehouseMlorFixture.Create(); var row = WarehouseMlorFixture.Existing(f); await Deactivate(f);
        Assert.False(row.IsActive); Assert.Equal(Now, row.EffectiveTo); Assert.Equal(2, row.Version); Assert.Equal(.25m, row.MinimumLifeRatio); Assert.Equal(12, row.MinimumLifeHours); Assert.Equal(Now.AddDays(-1), row.EffectiveFrom); Assert.Equal(Actor, row.UpdatedByUserId);
        var audit = Assert.Single(f.Store.Audits); Assert.Equal("RetailerMlorRuleDeactivated", audit.Action); Assert.Equal(row.Id, audit.EntityId); Assert.Equal("RetailerProductMlor", audit.EntityName); Assert.Equal(Actor, audit.UserAccountId); Assert.Equal(Now, audit.CreatedAt);
        using var old = JsonDocument.Parse(audit.OldValues!); Assert.Equal(.25m, old.RootElement.GetProperty("MinimumLifeRatio").GetDecimal()); Assert.Equal(12, old.RootElement.GetProperty("MinimumLifeHours").GetInt32()); Assert.Equal(2, old.RootElement.GetProperty("Version").GetInt32());
        using var changed = JsonDocument.Parse(audit.NewValues!); Assert.False(changed.RootElement.GetProperty("IsActive").GetBoolean()); Assert.Equal(Now, changed.RootElement.GetProperty("EffectiveTo").GetDateTimeOffset());
        Assert.Equal(1, f.Store.Saves); Assert.Empty(f.Store.AddedMlor); f.Tokens();
    }

    [Fact, Trait("CaseId", "WAREHOUSE-MLOR-DEACTIVATE-02"), Trait("Classification", "A")]
    public async Task Unknown_rule_is_reported_without_an_audit()
    { using var f = WarehouseMlorFixture.Create(); await f.Error(() => Deactivate(f), "not_found", "MLOR configuration was not found."); Assert.Empty(f.Store.Audits); }

    [Fact, Trait("CaseId", "WAREHOUSE-MLOR-DEACTIVATE-03"), Trait("Classification", "A")]
    public async Task Lookup_failure_preserves_the_active_rule()
    {
        using var f = WarehouseMlorFixture.Create(); var row = WarehouseMlorFixture.Existing(f); var error = new IOException("MLOR lookup unavailable"); f.Store.FailingMethod = "FindMlorAsync"; f.Store.Failure = error;
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => Deactivate(f))); Assert.True(row.IsActive); Assert.Null(row.EffectiveTo); Assert.Empty(f.Store.Audits); f.NoWrites();
    }

    [Fact, Trait("CaseId", "WAREHOUSE-MLOR-DEACTIVATE-04"), Trait("Classification", "A")]
    public async Task Save_failure_propagates_with_the_change_and_audit_staged()
    {
        using var f = WarehouseMlorFixture.Create(); var row = WarehouseMlorFixture.Existing(f); var error = new IOException("MLOR save unavailable"); f.Store.FailingMethod = "SaveChangesAsync"; f.Store.Failure = error;
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => Deactivate(f))); Assert.False(row.IsActive); Assert.Equal(Now, row.EffectiveTo); Assert.Equal("RetailerMlorRuleDeactivated", Assert.Single(f.Store.Audits).Action); Assert.Equal(0, f.Store.Saves); Assert.Empty(f.Store.AddedMlor); f.Tokens();
    }

    [Fact, Trait("CaseId", "WAREHOUSE-MLOR-DEACTIVATE-05"), Trait("Classification", "B")]
    public async Task Already_inactive_rule_preserves_its_end_time_without_saving()
    {
        using var f = WarehouseMlorFixture.Create(); var row = WarehouseMlorFixture.Existing(f, false); await Deactivate(f);
        Assert.False(row.IsActive); Assert.Equal(Now.AddHours(-1), row.EffectiveTo); Assert.Equal(2, row.Version); Assert.Empty(f.Store.Audits); Assert.Empty(f.Store.AddedMlor); f.NoWrites();
    }
}
