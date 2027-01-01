using FSCM.Application.Features.WarehouseConfiguration;
using FSCM.Domain.Entities;
using System.Text.Json;
using static FSCM.UnitTests.WarehouseConfiguration.WarehouseFixture;
namespace FSCM.UnitTests.WarehouseConfiguration;

internal static class WarehouseMlorFixture
{
    internal static readonly Guid RetailerId = Guid.Parse("b9000000-0000-0000-0000-000000000020");
    internal static readonly Guid ProductId = Guid.Parse("b9000000-0000-0000-0000-000000000021");
    internal static readonly Guid CategoryId = Guid.Parse("b9000000-0000-0000-0000-000000000022");
    internal static readonly Guid RuleId = Guid.Parse("b9000000-0000-0000-0000-000000000023");
    internal static WarehouseFixture Create()
    {
        var f = new WarehouseFixture(); f.Store.Retailer = new() { Id = RetailerId, Code = "10005000", Name = "Corner shop", Status = "Active", CreditTermDays = 7 };
        f.Store.Product = new() { Id = ProductId, Sku = "SKU01", Name = "Milk", Status = "Published", ProductCategoryId = CategoryId, ShelfLifeHours = 240 };
        f.Store.Category = new() { Id = CategoryId, Code = "CAT01", Name = "Milk category", IsActive = true }; return f;
    }
    internal static RetailerProductMlor Existing(WarehouseFixture f, bool active = true)
    {
        var row = new RetailerProductMlor { Id = RuleId, RetailerId = RetailerId, ProductId = ProductId, MinimumLifeRatio = .25m, MinimumLifeHours = 12, Version = 2, UpdatedByUserId = Actor, IsActive = active, EffectiveFrom = Now.AddDays(-1), EffectiveTo = active ? null : Now.AddHours(-1) }; f.Store.MlorRules.Add(row); return row;
    }
}

[Trait("ProductionMethod", "WarehouseConfigurationService.SetMlorAsync(Guid retailerId, Guid? productCategoryId, Guid? productId, decimal minimumLifeRatio, int? minimumLifeHours, Guid updatedByUserId, CancellationToken cancellationToken)")]
public sealed class WarehouseSetMlorTests
{
    private static Task<MlorResult> Set(WarehouseFixture f, decimal ratio = .5m, int? hours = 24, bool category = false)
        => f.Service.SetMlorAsync(WarehouseMlorFixture.RetailerId, category ? WarehouseMlorFixture.CategoryId : null, category ? null : WarehouseMlorFixture.ProductId, ratio, hours, Actor, f.Token);
    private static void Saved(WarehouseFixture f, MlorResult result, bool category = false, int version = 1, int? hours = 24)
    {
        var row = Assert.Single(f.Store.AddedMlor); Assert.NotEqual(Guid.Empty, row.Id); Assert.Equal(row.Id, result.Id); Assert.Equal(WarehouseMlorFixture.RetailerId, result.RetailerId); Assert.Equal("10005000", result.RetailerCode); Assert.Equal("Corner shop", result.RetailerName);
        Assert.Equal(category ? WarehouseMlorFixture.CategoryId : (Guid?)null, result.ProductCategoryId); Assert.Equal(category ? null : WarehouseMlorFixture.ProductId, result.ProductId); Assert.Equal(category ? "CAT01" : null, result.CategoryCode); Assert.Equal(category ? "Milk category" : null, result.CategoryName); Assert.Equal(category ? null : "SKU01", result.ProductSku); Assert.Equal(category ? null : "Milk", result.ProductName);
        Assert.Equal(.5m, result.MinimumLifeRatio); Assert.Equal(hours, result.MinimumLifeHours); Assert.Equal(version, result.Version); Assert.Equal(Actor, result.UpdatedByUserId); Assert.Equal(Now, result.EffectiveFrom); Assert.Null(result.EffectiveTo); Assert.True(result.IsActive);
        Assert.Equal(.5m, row.MinimumLifeRatio); Assert.Equal(hours, row.MinimumLifeHours); Assert.Equal(version, row.Version); Assert.True(row.IsActive); Assert.Equal(Now, row.EffectiveFrom); Assert.Null(row.EffectiveTo);
        var audit = Assert.Single(f.Store.Audits); Assert.Equal(Actor, audit.UserAccountId); Assert.Equal("RetailerProductMlor", audit.EntityName); Assert.Equal(row.Id, audit.EntityId); Assert.Equal("RetailerMlorRuleVersionCreated", audit.Action); Assert.Equal(Now, audit.CreatedAt);
        using var json = JsonDocument.Parse(audit.NewValues!); Assert.Equal(.5m, json.RootElement.GetProperty("MinimumLifeRatio").GetDecimal()); Assert.Equal(version, json.RootElement.GetProperty("Version").GetInt32()); Assert.Equal(WarehouseMlorFixture.RetailerId, json.RootElement.GetProperty("RetailerId").GetGuid());
        Assert.Equal(1, f.Store.Saves); f.Tokens();
    }
    private static async Task Rejected(WarehouseFixture f, Func<Task> action, string code, string message)
    { await f.Error(action, code, message); Assert.Empty(f.Store.AddedMlor); Assert.Empty(f.Store.Audits); }
    [Fact, Trait("CaseId", "WAREHOUSE-MLOR-SET-01"), Trait("Classification", "N")]
    public async Task First_SKU_rule_stores_hours_and_audit_version_one()
    {
        using var f = WarehouseMlorFixture.Create(); Saved(f, await Set(f)); Assert.Null(Assert.Single(f.Store.Audits).OldValues);
    }

    [Fact, Trait("CaseId", "WAREHOUSE-MLOR-SET-02"), Trait("Classification", "N")]
    public async Task First_category_rule_stores_category_metadata_without_hours()
    {
        using var f = WarehouseMlorFixture.Create(); Saved(f, await Set(f, hours: null, category: true), category: true, hours: null);
    }

    [Fact, Trait("CaseId", "WAREHOUSE-MLOR-SET-03"), Trait("Classification", "N")]
    public async Task Replacing_active_rule_closes_it_and_advances_version()
    {
        using var f = WarehouseMlorFixture.Create(); var old = WarehouseMlorFixture.Existing(f); Saved(f, await Set(f), version: 3); Assert.False(old.IsActive); Assert.Equal(Now, old.EffectiveTo); Assert.Equal(2, old.Version); using var json = JsonDocument.Parse(f.Store.Audits[0].OldValues!); Assert.Equal(old.Id, json.RootElement.GetProperty("Id").GetGuid()); Assert.Equal(.25m, json.RootElement.GetProperty("MinimumLifeRatio").GetDecimal()); Assert.Equal(12, json.RootElement.GetProperty("MinimumLifeHours").GetInt32()); Assert.Equal(2, json.RootElement.GetProperty("Version").GetInt32());
    }

    [Fact, Trait("CaseId", "WAREHOUSE-MLOR-SET-04"), Trait("Classification", "A")]
    public async Task Category_and_SKU_cannot_both_define_one_rule()
    {
        using var f = WarehouseMlorFixture.Create(); await Rejected(f, () => f.Service.SetMlorAsync(WarehouseMlorFixture.RetailerId, WarehouseMlorFixture.CategoryId, WarehouseMlorFixture.ProductId, .5m, null, Actor, f.Token), "validation_error", "Exactly one Category or SKU MLOR scope is required."); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "WAREHOUSE-MLOR-SET-05"), Trait("Classification", "A")]
    public async Task Unknown_retailer_cannot_receive_a_rule()
    {
        using var f = WarehouseMlorFixture.Create(); f.Store.Retailer = null; await Rejected(f, () => Set(f), "not_found", "Retailer was not found.");
    }

    [Fact, Trait("CaseId", "WAREHOUSE-MLOR-SET-06"), Trait("Classification", "A")]
    public async Task Unknown_product_cannot_receive_an_SKU_rule()
    {
        using var f = WarehouseMlorFixture.Create(); f.Store.Product = null; await Rejected(f, () => Set(f), "not_found", "Product was not found.");
    }

    [Fact, Trait("CaseId", "WAREHOUSE-MLOR-SET-07"), Trait("Classification", "A")]
    public async Task Category_scope_does_not_accept_minimum_hours()
    {
        using var f = WarehouseMlorFixture.Create(); await Rejected(f, () => Set(f, category: true), "validation_error", "Minimum life hours can only be set for an SKU scope.");
    }

    [Fact, Trait("CaseId", "WAREHOUSE-MLOR-SET-08"), Trait("Classification", "B")]
    public async Task Zero_ratio_is_rejected_before_dependency_lookup()
    {
        using var f = WarehouseMlorFixture.Create(); await Rejected(f, () => Set(f, 0), "validation_error", "Minimum life ratio must be greater than 0 and less than 1."); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "WAREHOUSE-MLOR-SET-09"), Trait("Classification", "B")]
    public async Task Ratio_one_is_rejected_before_dependency_lookup()
    {
        using var f = WarehouseMlorFixture.Create(); await Rejected(f, () => Set(f, 1), "validation_error", "Minimum life ratio must be greater than 0 and less than 1."); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "WAREHOUSE-MLOR-SET-10"), Trait("Classification", "B")]
    public async Task Minimum_hours_equal_to_product_shelf_life_is_accepted()
    {
        using var f = WarehouseMlorFixture.Create(); Saved(f, await Set(f, hours: 240), hours: 240);
    }

}
