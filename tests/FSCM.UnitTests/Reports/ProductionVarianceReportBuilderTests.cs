using FSCM.Application.Features.Reports;

namespace FSCM.UnitTests.Reports;

public sealed class ProductionVarianceReportBuilderTests
{
    private static readonly Guid ProductA = Guid.NewGuid();
    private static readonly Guid ProductB = Guid.NewGuid();
    private static readonly Guid Wh1 = Guid.NewGuid();
    private static readonly Guid Wh2 = Guid.NewGuid();

    private static IReadOnlyDictionary<Guid, WarehouseLookupRow> Warehouses() => new Dictionary<Guid, WarehouseLookupRow>
    {
        [Wh1] = new(Wh1, "WH1", "Kho 1"),
        [Wh2] = new(Wh2, "WH2", "Kho 2"),
    };

    [Fact]
    public void Validate_allows_366_day_leap_year_and_rejects_367_days_or_invalid_filters()
    {
        ProductionVarianceReportBuilder.Validate(new(new(2028, 1, 1), new(2028, 12, 31)));
        Assert.Throws<ReportOperationException>(() =>
            ProductionVarianceReportBuilder.Validate(new(new(2028, 1, 1), new(2029, 1, 1))));
        Assert.Throws<ReportOperationException>(() =>
            ProductionVarianceReportBuilder.Validate(new(new(2028, 1, 2), new(2028, 1, 1))));
        Assert.Throws<ReportOperationException>(() =>
            ProductionVarianceReportBuilder.Validate(new(new(2028, 1, 1), new(2028, 1, 31), ProductionLine: "LINE1")));
        Assert.Throws<ReportOperationException>(() =>
            ProductionVarianceReportBuilder.Validate(new(new(2028, 1, 1), new(2028, 1, 31), Status: "unknown")));
    }

    [Fact]
    public void Build_separates_scheduled_vs_supplemental_and_computes_warehouse_receipt_variance()
    {
        var day = new DateOnly(2028, 2, 10);
        var scheduled = new ScheduledVarianceSlice[]
        {
            new(day, ProductA, "SKU-A", "Sữa A", Wh1, "WH1", "Kho 1", "A", "Line A", 100),
            new(day, ProductA, "SKU-A", "Sữa A", Wh2, "WH2", "Kho 2", "UNASSIGNED", "Chưa xếp line / V1", 20),
        };
        var actuals = new FactoryProductionActualsReport(day, day,
            [
                new(day, "A", "Dây chuyền A", ProductA, "SKU-A", "Sữa A", 2, 4, 90, 15, 25, 30, 50),
                new(day, "B", "Dây chuyền B", ProductB, "SKU-B", "Sữa B", 1, 1, 0, 12, 12, 0, 0),
            ],
            [
                // Left factory = 80 (30 in transit + 50 received), physical received = 45 (5 missing/transit excluded)
                new(day, "A", ProductA, "SKU-A", "Sữa A", Wh1, 70, 10, 45, 5),
            ]);

        var result = ProductionVarianceReportBuilder.Build(
            new(day, day), scheduled, actuals, true, Warehouses(), ["Ghi chú test"]);

        Assert.True(result.FactoryAvailable);
        Assert.Equal(120, result.Summary.ScheduledCartons);
        Assert.Equal(90, result.Summary.ActualScheduledCartons);
        Assert.Equal(27, result.Summary.ActualSupplementalCartons);
        Assert.Equal(117, result.Summary.ActualTotalCartons);
        // Variance compares ActualScheduled (90) vs Scheduled (120) -> -30 (does not mask shortfall with 27 supplemental)
        Assert.Equal(-30, result.Summary.VarianceCartons);
        Assert.Equal(75m, result.Summary.FulfillmentPercent);
        Assert.Equal(80, result.Summary.DispatchedFromFactoryCartons);
        Assert.Equal(50, result.Summary.ReceivedAtWarehouseCartons);
        Assert.Equal(37, result.Summary.PackedAtFactoryCartons);
        Assert.Equal(1, result.Summary.ShortSkuCount);
        Assert.Equal(1, result.Summary.UnscheduledSkuCount);

        var skuA = Assert.Single(result.BySku, x => x.ProductId == ProductA);
        Assert.Equal(-30, skuA.VarianceCartons);
        Assert.Equal(ProductionVarianceStatus.Short, skuA.Status);

        var skuB = Assert.Single(result.BySku, x => x.ProductId == ProductB);
        Assert.Equal(0, skuB.ScheduledCartons);
        Assert.Null(skuB.FulfillmentPercent);
        Assert.Equal(ProductionVarianceStatus.Unscheduled, skuB.Status);

        // Tab 4 warehouse variance = ReceivedScheduled (45) - ScheduledForWarehouse (100) = -55
        var wh1Row = Assert.Single(result.ByWarehouse, x => x.WarehouseId == Wh1 && x.ProductId == ProductA);
        Assert.Equal(80, wh1Row.DispatchedTotalCartons);
        Assert.Equal(50, wh1Row.ReceivedTotalCartons);
        Assert.Equal(30, wh1Row.InTransitCartons);
        Assert.Equal(-55, wh1Row.WarehouseVarianceCartons);
        Assert.Equal(45m, wh1Row.WarehouseFulfillmentPercent);
        Assert.Equal(ProductionVarianceStatus.Short, wh1Row.Status);
    }

    [Fact]
    public void Build_isolates_warehouse_and_status_filters_and_reconciles_line_filter()
    {
        var day = new DateOnly(2028, 2, 10);
        var scheduled = new ScheduledVarianceSlice[]
        {
            new(day, ProductA, "SKU-A", "Sữa A", Wh1, "WH1", "Kho 1", "A", null, 50),
            new(day, ProductA, "SKU-A", "Sữa A", Wh2, "WH2", "Kho 2", "B", null, 30),
        };
        var actuals = new FactoryProductionActualsReport(day, day,
            [
                new(day, "A", "Line A", ProductA, "SKU-A", "Sữa A", 1, 2, 50, 0, 10, 0, 40),
                new(day, "B", "Line B", ProductA, "SKU-A", "Sữa A", 1, 1, 40, 0, 0, 10, 30),
            ],
            [
                new(day, "A", ProductA, "SKU-A", "Sữa A", Wh1, 40, 0, 40, 0),
                new(day, "B", ProductA, "SKU-A", "SKU-A", Wh2, 40, 0, 30, 0),
            ]);

        // Filtering by line A keeps Summary, BySku, ByDate, ByLine, and ByWarehouse reconciled to Line A.
        var byLine = ProductionVarianceReportBuilder.Build(
            new(day, day, ProductionLine: "a"), scheduled, actuals, true, Warehouses(), []);
        Assert.Equal(50, byLine.Summary.ScheduledCartons);
        Assert.Equal(50, byLine.Summary.ActualScheduledCartons);
        Assert.Equal(0, byLine.Summary.VarianceCartons);
        Assert.Equal(40, byLine.Summary.ReceivedAtWarehouseCartons);
        var whA = Assert.Single(byLine.ByWarehouse);
        Assert.Equal(Wh1, whA.WarehouseId);
        Assert.Equal(50, whA.ScheduledForWarehouseCartons);
        Assert.Equal(40, whA.ReceivedScheduledCartons);

        // Filtering by warehouseId affects ONLY ByWarehouse; filtering by status leaves Summary untouched.
        var whOnly = ProductionVarianceReportBuilder.Build(
            new(day, day, WarehouseId: Wh2, Status: ProductionVarianceStatus.Over), scheduled, actuals, true, Warehouses(), []);
        Assert.Equal(80, whOnly.Summary.ScheduledCartons);
        Assert.Equal(90, whOnly.Summary.ActualScheduledCartons);
        Assert.Equal(1, whOnly.Summary.OverSkuCount);
        Assert.Single(whOnly.BySku);
        Assert.Empty(whOnly.ByWarehouse); // Wh2 is OnTarget (30 vs 30), excluded by Status=Over

        // Searching by warehouse code matches Tab 4 while keeping Summary consistent with SKU/ProductName scope.
        var byWhSearch = ProductionVarianceReportBuilder.Build(
            new(day, day, Search: "WH1"), scheduled, actuals, true, Warehouses(), []);
        Assert.Equal(0, byWhSearch.Summary.ScheduledCartons);
        Assert.Equal(0, byWhSearch.Summary.DispatchedFromFactoryCartons);
        Assert.Empty(byWhSearch.BySku);
        var whMatch = Assert.Single(byWhSearch.ByWarehouse);
        Assert.Equal(Wh1, whMatch.WarehouseId);
    }

    [Fact]
    public void Build_degrades_gracefully_when_factory_is_unavailable()
    {
        var day = new DateOnly(2028, 2, 10);
        var scheduled = new ScheduledVarianceSlice[]
        {
            new(day, ProductA, "SKU-A", "Sữa A", Wh1, "WH1", "Kho 1", "A", null, 45),
        };
        var result = ProductionVarianceReportBuilder.Build(
            new(day, day), scheduled, null, false, Warehouses(), ["Factory offline"]);

        Assert.False(result.FactoryAvailable);
        Assert.Equal(45, result.Summary.ScheduledCartons);
        Assert.Null(result.Summary.ActualScheduledCartons);
        Assert.Null(result.Summary.ActualTotalCartons);
        Assert.Null(result.Summary.VarianceCartons);
        Assert.Null(result.Summary.FulfillmentPercent);
        var row = Assert.Single(result.BySku);
        Assert.Equal(45, row.ScheduledCartons);
        Assert.Null(row.ActualTotalCartons);
        Assert.Null(row.VarianceCartons);
        Assert.Equal(ProductionVarianceStatus.Unavailable, row.Status);
    }
}
