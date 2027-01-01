using FSCM.Application.Features.Inventory;
using FSCM.Application.Features.ProductionPlanning;

namespace FSCM.UnitTests.ProductionPlanning;

[Trait("ProductionMethod", "ProductionSupply.Net(ProductionSupplySnapshot snapshot, IEnumerable<ProductionSupplyRequest> requests)")]
public sealed class ProductionSupplyNetTests
{
    private static readonly Guid Product = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Warehouse = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Other = Guid.Parse("44444444-4444-4444-4444-444444444444");
    private static readonly DateOnly February = new(2027,2,1);
    private static ProductionSupplyLot Lot(decimal amount, DateOnly? expiry = null) => new(Product, Warehouse, amount, expiry ?? new(2027,2,28));
    private static ProductionSupplySnapshot Snapshot(params ProductionSupplyLot[] lots) => new(February, lots,
        new Dictionary<Guid, ProductionShelfLife> { [Product] = new(60, 0) }, []);
    private static ProductionSupplyRequest Request(decimal forecast = 28m, int safety = 0, int transit = 0) => new(February, Product, Warehouse, forecast, safety, transit);
    private static ProductionSupplyBreakdown Only(Dictionary<(DateOnly Month, Guid ProductId, Guid WarehouseId), ProductionSupplyBreakdown> result, DateOnly? month = null)
    { var row = Assert.Single(result); Assert.Equal((month ?? February, Product, Warehouse), row.Key); return row.Value; }

    [Fact, Trait("CaseId", "PRODUCTION-NET-01"), Trait("Classification", "N")]
    public void Current_month_window_uses_FEFO_before_start_excludes_later_arrival_and_preserves_snapshot()
    {
        var january = new DateOnly(2027,1,1);
        var lots = new[] { Lot(10), Lot(6, new(2027,1,20)), Lot(50) with { DispatchedOn = new(2027,1,18) }, Lot(66) with { ProductId = Other }, Lot(77) with { WarehouseId = Other } };
        var snapshot = Snapshot(lots) with { Today = new(2027,1,11), Warnings = ["snapshot warning"], ShelfLife = new Dictionary<Guid, ProductionShelfLife> { [Product] = new(60, 5) } };
        var request = Request(6m, 2, 1) with { Month = january, StartDate = new(2027,1,16), EndDate = new(2027,1,18), PriorMonthlyDemand = 31m };
        var row = Only(ProductionSupply.Net(snapshot, [request]), january);
        // Five cartons consumed before the range, one short-dated carton expires, then six are consumed.
        Expected(row, forecast: 6m, suggested: 0, safety: 4, safetyDays: 2, transit: 1, opening: 16m, expired: 1m, prior: 5m, usable: 10m, net: 0m, closing: 4m,
            minimumRemaining: 5, warnings: ["snapshot warning", ExpiredWarning]);
        Assert.Equal(new[] { 10m, 6m, 50m, 66m, 77m }, lots.Select(l => l.Cartons)); Assert.Equal(new[] { "snapshot warning" }, snapshot.Warnings);
        Assert.Equal(6m, request.Forecast); Assert.Equal(31m, request.PriorMonthlyDemand);
    }

    [Fact, Trait("CaseId", "PRODUCTION-NET-02"), Trait("Classification", "N")]
    public void Late_receipt_cannot_cover_prior_days_and_is_carried_to_the_next_month_only_once()
    {
        var january = new DateOnly(2027,1,1); var lot = Lot(31m) with { DispatchedOn = january };
        var snapshot = Snapshot(lot) with { Today = january };
        var first = Request(31m, transit: 10) with { Month = january }; var second = Request(28m, transit: 10);
        var result = ProductionSupply.Net(snapshot, [second, first]); Assert.Equal(2, result.Count);
        Expected(result[(january, Product, Warehouse)], forecast: 31m, suggested: 10, transit: 10, inbound: 31m, usable: 21m, net: 10m, closing: 10m, deferred: 10m,
            warnings: ["Hàng đến muộn trong tháng được chuyển sang kỳ sau để tránh bù trừ ngược ngày."]);
        Expected(result[(February, Product, Warehouse)], suggested: 18, transit: 10, opening: 10m, usable: 10m, net: 18m, closing: 0m);
        Assert.Equal(31m, lot.Cartons); Assert.Equal(january, lot.DispatchedOn);
    }

    [Fact, Trait("CaseId", "PRODUCTION-NET-03"), Trait("Classification", "N")]
    public void Fixed_production_and_fractional_monthly_demand_carry_actual_surplus_without_reusing_stock()
    {
        var january = new DateOnly(2027,1,1); var march = new DateOnly(2027,3,1);
        var snapshot = Snapshot(Lot(10m, new(2027,1,6))) with { Today = january, ShelfLife = new Dictionary<Guid, ProductionShelfLife> { [Product] = new(6, 2) } };
        var first = Request(31m, transit: 1) with { Month = january, FixedProduction = 29 };
        var second = Request(28.5m, 2, 1); var third = Request(31m, transit: 1) with { Month = march };
        var result = ProductionSupply.Net(snapshot, [third, second, first]); Assert.Equal(3, result.Count);
        // January sells four before the MLOR cutoff and expires six. Fixed production leaves two.
        Expected(result[(january, Product, Warehouse)], forecast: 31m, suggested: 27, transit: 1, opening: 10m, expired: 6m, usable: 4m, net: 27m, closing: 2m, fixedProduction: 29,
            minimumRemaining: 2, shelfLife: 6, warnings: [ExpiredWarning]);
        // ceil(28.5 * 2 / 28) = 3 safety cartons; ceil(28.5 + 3 - 2) = 30, leaving 3.5.
        Expected(result[(February, Product, Warehouse)], forecast: 28.5m, suggested: 30, safety: 3, safetyDays: 2, transit: 1, opening: 2m, usable: 2m, net: 29.5m, closing: 3.5m,
            minimumRemaining: 2, shelfLife: 6);
        // February surplus arrives February 28; after transit and MLOR it is sellable through March 3.
        Expected(result[(march, Product, Warehouse)], forecast: 31m, suggested: 28, transit: 1, opening: 3.5m, expired: 0.5m, usable: 3m, net: 28m,
            minimumRemaining: 2, shelfLife: 6, warnings: [ExpiredWarning]);
        Assert.Equal(29, first.FixedProduction); Assert.Equal(10m, Assert.Single(snapshot.Lots).Cartons);
    }

    [Fact, Trait("CaseId", "PRODUCTION-NET-04"), Trait("Classification", "A")]
    public void Overdue_unconfirmed_dispatch_is_excluded_and_reported()
    {
        var lot = Lot(50m) with { DispatchedOn = new(2027,1,28) };
        var row = Only(ProductionSupply.Net(Snapshot(lot), [Request(transit: 2)]));
        Expected(row, transit: 2, warnings: ["Có chuyến đã quá ngày dự kiến nhận. Không trừ lượng chưa xác nhận này."]);
        Assert.Equal(50m, lot.Cartons);
    }

    [Fact, Trait("CaseId", "PRODUCTION-NET-05"), Trait("Classification", "A")]
    public void Fixed_zero_production_keeps_recommendation_visible_and_warns_about_unmet_demand()
    {
        var row = Only(ProductionSupply.Net(Snapshot(Lot(10m)), [Request() with { FixedProduction = 0 }]));
        Expected(row, suggested: 18, opening: 10m, usable: 10m, net: 18m, fixedProduction: 0,
            warnings: ["Kế hoạch cố định không đủ đáp ứng nhu cầu dự báo."]);
    }

    [Fact, Trait("CaseId", "PRODUCTION-NET-06"), Trait("Classification", "A")]
    public void Negative_forecast_is_rejected_without_mutating_the_input_snapshot()
    {
        var snapshot = Snapshot(Lot(10m)); var request = Request(-1m);
        var error = Assert.Throws<InventoryOperationException>(() => ProductionSupply.Net(snapshot, [request]));
        Assert.Equal("validation_error", error.Code); Assert.Equal("Kỳ hoặc tham số tính nhu cầu sản xuất không hợp lệ.", error.Message);
        Assert.Equal(10m, Assert.Single(snapshot.Lots).Cartons); Assert.Equal(-1m, request.Forecast); Assert.Empty(snapshot.Warnings);
    }

    [Fact, Trait("CaseId", "PRODUCTION-NET-07"), Trait("Classification", "B")]
    public void Zero_forecast_has_no_safety_requirement_even_at_maximum_safety_days()
    {
        var row = Only(ProductionSupply.Net(Snapshot(), [Request(0m, 365)]));
        Expected(row, forecast: 0m, suggested: 0, safetyDays: 365, net: 0m);
    }

    [Fact, Trait("CaseId", "PRODUCTION-NET-08"), Trait("Classification", "B")]
    public void Stock_exactly_equal_to_demand_requires_no_new_production_or_surplus()
    {
        var snapshot = Snapshot(Lot(28m)); var row = Only(ProductionSupply.Net(snapshot, [Request()]));
        Expected(row, suggested: 0, opening: 28m, usable: 28m, net: 0m); Assert.Equal(28m, snapshot.Lots[0].Cartons);
    }

    [Fact, Trait("CaseId", "PRODUCTION-NET-09"), Trait("Classification", "B")]
    public void Stock_expiring_on_window_end_meets_demand_but_cannot_supply_next_day_safety()
    {
        var snapshot = Snapshot(Lot(56m, new(2027,2,28))); var row = Only(ProductionSupply.Net(snapshot, [Request(safety: 1)]));
        Expected(row, suggested: 1, safety: 1, safetyDays: 1, opening: 56m, expired: 28m, usable: 28m, net: 1m, closing: 1m, warnings: [ExpiredWarning]);
        Assert.Equal(56m, snapshot.Lots[0].Cartons);
    }

    [Fact, Trait("CaseId", "PRODUCTION-NET-10"), Trait("Classification", "B")]
    public void Repeating_partial_forecast_is_rounded_before_ceiling_the_safety_target()
    {
        // Five selected days of a 28-day month: rounded decimal representation of 5/28.
        const decimal forecast = 0.1785714285714285714285714286m;
        var snapshot = Snapshot() with { Today = new(2027,2,24) };
        var request = Request(forecast, 28) with { StartDate = new(2027,2,24), EndDate = new(2027,2,28) };
        var row = Only(ProductionSupply.Net(snapshot, [request]));
        Expected(row, forecast: forecast, suggested: 2, safety: 1, safetyDays: 28, net: 1.1785714285714285714285714286m, closing: 1.8214285714285714285714285714m);
    }

    private const string ExpiredWarning = "Đã loại phần tồn quá hạn hoặc không còn đủ hạn dùng tối thiểu.";
    private static void Expected(ProductionSupplyBreakdown row, decimal forecast = 28m, int suggested = 28, int safety = 0, int safetyDays = 0, int transit = 0,
        decimal opening = 0m, decimal inbound = 0m, decimal expired = 0m, decimal prior = 0m, decimal usable = 0m, decimal net = 28m, decimal closing = 0m,
        int? fixedProduction = null, decimal deferred = 0m, int minimumRemaining = 0, int? shelfLife = 60, string[]? warnings = null)
    {
        Assert.Equal(suggested, row.SuggestedCartons); Assert.Equal(forecast, row.Forecast); Assert.Equal(safety, row.SafetyCartons); Assert.Equal(safetyDays, row.SafetyDays); Assert.Equal(transit, row.TransitDays);
        Assert.Equal(opening, row.OpeningStock); Assert.Equal(inbound, row.InboundCartons); Assert.Equal(expired, row.ExpiredCartons); Assert.Equal(prior, row.PriorConsumption);
        Assert.Equal(usable, row.UsableStock); Assert.Equal(net, row.NetRequirement); Assert.Equal(closing, row.ClosingStock); Assert.Equal(fixedProduction, row.FixedProduction);
        Assert.Equal(deferred, row.DeferredCartons); Assert.Equal(minimumRemaining, row.MinimumRemainingDays); Assert.Equal(shelfLife, row.ShelfLifeDays); Assert.Equal(warnings ?? [], row.Warnings);
    }
}
