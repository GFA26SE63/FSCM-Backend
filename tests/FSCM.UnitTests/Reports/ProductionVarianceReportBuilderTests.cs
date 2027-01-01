using FSCM.Application.Features.Reports;

namespace FSCM.UnitTests.Reports;

// Source-driven replacements for the upstream multi-scenario facts. Quantities below
// follow the production-plan-vs-actual design: scheduled variance excludes supplemental
// production; warehouse variance uses physical scheduled receipts. No provider is called.

[Trait("ProductionMethod", "ProductionVarianceReportBuilder.Validate(ProductionVarianceReportQuery query)")]
public sealed class ProductionVarianceValidationTests
{
    [Fact, Trait("CaseId", "VAR-VALIDATE-01"), Trait("Classification", "N")]
    public void An_ordinary_month_is_valid()
    {
        var query = new ProductionVarianceReportQuery(new(2027, 1, 1), new(2027, 1, 31));
        ProductionVarianceReportBuilder.Validate(query);
        Assert.Equal(new DateOnly(2027, 1, 31), query.ToDate);
    }

    [Fact, Trait("CaseId", "VAR-VALIDATE-02"), Trait("Classification", "N")]
    public void Valid_filters_are_checked_without_rewriting_the_query()
    {
        var query = new ProductionVarianceReportQuery(new(2027, 1, 1), new(2027, 1, 31), ProductionLine: " a ", Status: " SHORT ");
        ProductionVarianceReportBuilder.Validate(query);
        Assert.Equal(" a ", query.ProductionLine); Assert.Equal(" SHORT ", query.Status);
    }

    [Fact, Trait("CaseId", "VAR-VALIDATE-03"), Trait("Classification", "A")]
    public void Reversed_dates_are_rejected()
    {
        var error = Assert.Throws<ReportOperationException>(() => ProductionVarianceReportBuilder.Validate(new(new(2027, 1, 2), new(2027, 1, 1))));
        Assert.Equal("validation_error", error.Code); Assert.Equal("Chọn khoảng ngày hợp lệ, tối đa 366 ngày.", error.Message);
    }

    [Fact, Trait("CaseId", "VAR-VALIDATE-04"), Trait("Classification", "A")]
    public void An_invalid_line_filter_is_rejected()
    {
        var error = Assert.Throws<ReportOperationException>(() => ProductionVarianceReportBuilder.Validate(new(new(2027, 1, 1), new(2027, 1, 2), ProductionLine: "LINE1")));
        Assert.Equal("validation_error", error.Code); Assert.Equal("Mã dây chuyền phải là một chữ cái A–Z hoặc UNASSIGNED.", error.Message);
    }

    [Fact, Trait("CaseId", "VAR-VALIDATE-05"), Trait("Classification", "A")]
    public void An_invalid_status_filter_is_rejected()
    {
        var error = Assert.Throws<ReportOperationException>(() => ProductionVarianceReportBuilder.Validate(new(new(2027, 1, 1), new(2027, 1, 2), Status: "unknown")));
        Assert.Equal("validation_error", error.Code); Assert.Equal("Trạng thái đối chiếu không hợp lệ.", error.Message);
    }

    [Fact, Trait("CaseId", "VAR-VALIDATE-06"), Trait("Classification", "B")]
    public void The_default_from_date_is_not_a_report_period()
    {
        var error = Assert.Throws<ReportOperationException>(() => ProductionVarianceReportBuilder.Validate(new(default, new(2027, 1, 1))));
        Assert.Equal("validation_error", error.Code); Assert.Equal("Chọn khoảng ngày hợp lệ, tối đa 366 ngày.", error.Message);
    }

    [Fact, Trait("CaseId", "VAR-VALIDATE-07"), Trait("Classification", "B")]
    public void The_maximum_to_date_is_rejected()
    {
        var error = Assert.Throws<ReportOperationException>(() => ProductionVarianceReportBuilder.Validate(new(DateOnly.MaxValue.AddDays(-1), DateOnly.MaxValue)));
        Assert.Equal("validation_error", error.Code); Assert.Equal("Chọn khoảng ngày hợp lệ, tối đa 366 ngày.", error.Message);
    }

    [Fact, Trait("CaseId", "VAR-VALIDATE-08"), Trait("Classification", "B")]
    public void An_inclusive_366_day_leap_year_is_allowed()
    {
        Assert.Null(Record.Exception(() => ProductionVarianceReportBuilder.Validate(new(new(2028, 1, 1), new(2028, 12, 31)))));
    }

    [Fact, Trait("CaseId", "VAR-VALIDATE-09"), Trait("Classification", "B")]
    public void An_inclusive_367_day_period_is_rejected()
    {
        var error = Assert.Throws<ReportOperationException>(() => ProductionVarianceReportBuilder.Validate(new(new(2028, 1, 1), new(2029, 1, 1))));
        Assert.Equal("validation_error", error.Code); Assert.Equal("Chọn khoảng ngày hợp lệ, tối đa 366 ngày.", error.Message);
    }

    [Fact, Trait("CaseId", "VAR-VALIDATE-10"), Trait("Classification", "B")]
    public void A_single_day_period_is_allowed()
    {
        Assert.Null(Record.Exception(() => ProductionVarianceReportBuilder.Validate(new(new(2027, 1, 1), new(2027, 1, 1)))));
    }

}

[Trait("ProductionMethod", "ProductionVarianceReportBuilder.NormalizeLine(string? value)")]
public sealed class ProductionVarianceLineFilterTests
{
    [Fact, Trait("CaseId", "VAR-LINE-01"), Trait("Classification", "N")]
    public void Lowercase_line_codes_are_canonicalized()
    {
        Assert.Equal("B", ProductionVarianceReportBuilder.NormalizeLine("b"));
    }

    [Fact, Trait("CaseId", "VAR-LINE-02"), Trait("Classification", "N")]
    public void Surrounding_whitespace_is_removed()
    {
        Assert.Equal("C", ProductionVarianceReportBuilder.NormalizeLine(" C "));
    }

    [Fact, Trait("CaseId", "VAR-LINE-03"), Trait("Classification", "N")]
    public void The_legacy_unassigned_line_has_a_canonical_token()
    {
        Assert.Equal("UNASSIGNED", ProductionVarianceReportBuilder.NormalizeLine(" unassigned "));
    }

    [Fact, Trait("CaseId", "VAR-LINE-04"), Trait("Classification", "A")]
    public void An_alphanumeric_code_is_not_a_single_line_letter()
    {
        var error = Assert.Throws<ReportOperationException>(() => ProductionVarianceReportBuilder.NormalizeLine("A1"));
        Assert.Equal("validation_error", error.Code); Assert.Equal("Mã dây chuyền phải là một chữ cái A–Z hoặc UNASSIGNED.", error.Message);
    }

    [Fact, Trait("CaseId", "VAR-LINE-05"), Trait("Classification", "A")]
    public void Accented_letters_do_not_extend_the_ASCII_line_catalog()
    {
        var error = Assert.Throws<ReportOperationException>(() => ProductionVarianceReportBuilder.NormalizeLine("Á"));
        Assert.Equal("validation_error", error.Code); Assert.Equal("Mã dây chuyền phải là một chữ cái A–Z hoặc UNASSIGNED.", error.Message);
    }

    [Fact, Trait("CaseId", "VAR-LINE-06"), Trait("Classification", "A")]
    public void Multiple_letters_are_not_a_line_code()
    {
        var error = Assert.Throws<ReportOperationException>(() => ProductionVarianceReportBuilder.NormalizeLine("AB"));
        Assert.Equal("validation_error", error.Code); Assert.Equal("Mã dây chuyền phải là một chữ cái A–Z hoặc UNASSIGNED.", error.Message);
    }

    [Fact, Trait("CaseId", "VAR-LINE-07"), Trait("Classification", "B")]
    public void An_absent_filter_means_all_lines()
    {
        Assert.Null(ProductionVarianceReportBuilder.NormalizeLine(null));
    }

    [Fact, Trait("CaseId", "VAR-LINE-08"), Trait("Classification", "B")]
    public void An_empty_filter_means_all_lines()
    {
        Assert.Null(ProductionVarianceReportBuilder.NormalizeLine(""));
    }

    [Fact, Trait("CaseId", "VAR-LINE-09"), Trait("Classification", "B")]
    public void The_first_allowed_letter_is_accepted()
    {
        Assert.Equal("A", ProductionVarianceReportBuilder.NormalizeLine("A"));
    }

    [Fact, Trait("CaseId", "VAR-LINE-10"), Trait("Classification", "B")]
    public void The_last_allowed_letter_is_accepted()
    {
        Assert.Equal("Z", ProductionVarianceReportBuilder.NormalizeLine("Z"));
    }

}

[Trait("ProductionMethod", "ProductionVarianceReportBuilder.NormalizeStatus(string? value)")]
public sealed class ProductionVarianceStatusFilterTests
{
    [Fact, Trait("CaseId", "VAR-STATUS-01"), Trait("Classification", "N")]
    public void short_is_a_supported_status()
    {
        Assert.Equal("short", ProductionVarianceReportBuilder.NormalizeStatus(" SHORT "));
    }

    [Fact, Trait("CaseId", "VAR-STATUS-02"), Trait("Classification", "N")]
    public void on_target_is_a_supported_status()
    {
        Assert.Equal("on_target", ProductionVarianceReportBuilder.NormalizeStatus(" ON_TARGET "));
    }

    [Fact, Trait("CaseId", "VAR-STATUS-03"), Trait("Classification", "N")]
    public void over_is_a_supported_status()
    {
        Assert.Equal("over", ProductionVarianceReportBuilder.NormalizeStatus(" OVER "));
    }

    [Fact, Trait("CaseId", "VAR-STATUS-04"), Trait("Classification", "N")]
    public void unscheduled_is_a_supported_status()
    {
        Assert.Equal("unscheduled", ProductionVarianceReportBuilder.NormalizeStatus(" UNSCHEDULED "));
    }

    [Fact, Trait("CaseId", "VAR-STATUS-05"), Trait("Classification", "N")]
    public void unavailable_is_a_supported_status()
    {
        Assert.Equal("unavailable", ProductionVarianceReportBuilder.NormalizeStatus(" UNAVAILABLE "));
    }

    [Fact, Trait("CaseId", "VAR-STATUS-06"), Trait("Classification", "A")]
    public void An_unknown_status_is_rejected()
    {
        var error = Assert.Throws<ReportOperationException>(() => ProductionVarianceReportBuilder.NormalizeStatus("unknown"));
        Assert.Equal("validation_error", error.Code); Assert.Equal("Trạng thái đối chiếu không hợp lệ.", error.Message);
    }

    [Fact, Trait("CaseId", "VAR-STATUS-07"), Trait("Classification", "A")]
    public void A_valid_token_prefix_is_not_a_complete_status()
    {
        var error = Assert.Throws<ReportOperationException>(() => ProductionVarianceReportBuilder.NormalizeStatus("shorter"));
        Assert.Equal("validation_error", error.Code); Assert.Equal("Trạng thái đối chiếu không hợp lệ.", error.Message);
    }

    [Fact, Trait("CaseId", "VAR-STATUS-08"), Trait("Classification", "B")]
    public void An_absent_filter_means_all_statuses()
    {
        Assert.Null(ProductionVarianceReportBuilder.NormalizeStatus(null));
    }

    [Fact, Trait("CaseId", "VAR-STATUS-09"), Trait("Classification", "B")]
    public void An_empty_filter_means_all_statuses()
    {
        Assert.Null(ProductionVarianceReportBuilder.NormalizeStatus(""));
    }

    [Fact, Trait("CaseId", "VAR-STATUS-10"), Trait("Classification", "B")]
    public void Whitespace_only_means_all_statuses()
    {
        Assert.Null(ProductionVarianceReportBuilder.NormalizeStatus(" \t "));
    }

}

[Trait("ProductionMethod", "ProductionVarianceReportBuilder.Build(ProductionVarianceReportQuery query, IReadOnlyCollection<ScheduledVarianceSlice> scheduled, FactoryProductionActualsReport? actuals, bool factoryAvailable, IReadOnlyDictionary<Guid, WarehouseLookupRow> warehouses, IReadOnlyList<string> notes)")]
public sealed class ProductionVarianceBuildTests
{
    [Fact, Trait("CaseId", "VAR-BUILD-01"), Trait("Classification", "N")]
    public void Supplemental_production_does_not_hide_a_scheduled_shortfall()
    {
        var f = new VarianceFixture();
        var result = f.Build();
        Assert.Equal(new ProductionVarianceSummary(100, 80, 50, 130, -20, 80m, 100, 60, 30, 1, 0, 0, 0), result.Summary);
        var sku = Assert.Single(result.BySku);
        Assert.Equal(new ProductionVarianceSkuRow(VarianceFixture.Product, "SKU-A", "Sữa A", 100, 80, 50, 130, -20, 80m, 100, 60, 30, "short"), sku);
        Assert.Equal(2, result.ByWarehouse.Length);
        var warehouse = Assert.Single(result.ByWarehouse, r => r.WarehouseId == VarianceFixture.Wh1);
        Assert.Equal((60L, 70L, 40L, 30L, -30L, 50m), (warehouse.ScheduledForWarehouseCartons,
            warehouse.DispatchedTotalCartons!.Value, warehouse.ReceivedTotalCartons!.Value, warehouse.InTransitCartons!.Value,
            warehouse.WarehouseVarianceCartons!.Value, warehouse.WarehouseFulfillmentPercent!.Value));
        Assert.Equal("short", warehouse.Status); Assert.True(result.FactoryAvailable);
        Assert.Equal(VarianceFixture.Day, result.FromDate); Assert.Equal(VarianceFixture.Day, result.ToDate);
    }

    [Fact, Trait("CaseId", "VAR-BUILD-02"), Trait("Classification", "N")]
    public void Line_filter_scopes_every_metric_to_the_selected_line()
    {
        var f = new VarianceFixture();
        f.Scheduled.Add(new(VarianceFixture.Day, VarianceFixture.Product, "SKU-A", "Sữa A", VarianceFixture.Wh1, "WH1", "Kho 1", "B", null, 10));
        f.Lines.Add(new(VarianceFixture.Day, "B", null, VarianceFixture.Product, "SKU-A", "Sữa A", 1, 1, 12, 0, 12, 0, 0));
        var result = f.Build(new(VarianceFixture.Day, VarianceFixture.Day, ProductionLine: " a "));
        Assert.Equal(100, result.Summary.ScheduledCartons); Assert.Equal(80, result.Summary.ActualScheduledCartons);
        Assert.Equal(-20, result.Summary.VarianceCartons); Assert.Equal(60, result.Summary.ReceivedAtWarehouseCartons);
        Assert.Equal("A", Assert.Single(result.ByLine).ProductionLine); Assert.Equal("A", Assert.Single(result.LineSummaries).ProductionLine);
        Assert.Equal(100, Assert.Single(result.ByDate).ScheduledCartons); Assert.Equal(100, Assert.Single(result.BySku).ScheduledCartons);
        Assert.Equal(2, result.ByWarehouse.Length); Assert.Equal(100, result.ByWarehouse.Sum(r => r.ScheduledForWarehouseCartons));
    }

    [Fact, Trait("CaseId", "VAR-BUILD-03"), Trait("Classification", "N")]
    public void Warehouse_filter_changes_only_the_warehouse_view()
    {
        var f = new VarianceFixture();
        var result = f.Build(new(VarianceFixture.Day, VarianceFixture.Day, WarehouseId: VarianceFixture.Wh2));
        Assert.Equal(100, result.Summary.ScheduledCartons); Assert.Equal(80, result.Summary.ActualScheduledCartons);
        Assert.Equal(100, Assert.Single(result.BySku).ScheduledCartons); Assert.Equal(100, Assert.Single(result.ByLine).ScheduledCartons);
        var row = Assert.Single(result.ByWarehouse); Assert.Equal(VarianceFixture.Wh2, row.WarehouseId);
        Assert.Equal((40L, 30L, 20L, 10L, -20L, 50m), (row.ScheduledForWarehouseCartons,
            row.DispatchedTotalCartons!.Value, row.ReceivedTotalCartons!.Value, row.InTransitCartons!.Value,
            row.WarehouseVarianceCartons!.Value, row.WarehouseFulfillmentPercent!.Value));
    }

    [Fact, Trait("CaseId", "VAR-BUILD-04"), Trait("Classification", "N")]
    public void Status_filter_does_not_recalculate_summary_or_line_summaries()
    {
        var f = new VarianceFixture(); f.AddUnscheduled();
        var result = f.Build(new(VarianceFixture.Day, VarianceFixture.Day, Status: " SHORT "));
        Assert.Equal(1, result.Summary.ShortSkuCount); Assert.Equal(1, result.Summary.UnscheduledSkuCount);
        Assert.Equal(142, result.Summary.ActualTotalCartons);
        Assert.Equal(VarianceFixture.Product, Assert.Single(result.BySku).ProductId);
        Assert.Equal(VarianceFixture.Product, Assert.Single(result.ByDate).ProductId);
        Assert.Equal(VarianceFixture.Product, Assert.Single(result.ByLine).ProductId);
        Assert.Equal(2, result.LineSummaries.Length);
    }

    [Fact, Trait("CaseId", "VAR-BUILD-05"), Trait("Classification", "N")]
    public void Searching_a_warehouse_code_keeps_warehouse_matches_without_inventing_sku_matches()
    {
        var f = new VarianceFixture();
        var result = f.Build(new(VarianceFixture.Day, VarianceFixture.Day, Search: " wh1 "));
        Assert.Equal(0, result.Summary.ScheduledCartons); Assert.Equal(0, result.Summary.ActualTotalCartons);
        Assert.Empty(result.BySku); Assert.Empty(result.ByDate); Assert.Empty(result.ByLine);
        var row = Assert.Single(result.ByWarehouse); Assert.Equal(VarianceFixture.Wh1, row.WarehouseId);
        Assert.Equal(60, row.ScheduledForWarehouseCartons); Assert.Equal(40, row.ReceivedTotalCartons);
    }

    [Fact, Trait("CaseId", "VAR-BUILD-06"), Trait("Classification", "N")]
    public void Line_options_use_factory_labels_and_put_unassigned_last()
    {
        var f = new VarianceFixture();
        f.Scheduled.Add(new(VarianceFixture.Day, VarianceFixture.Product, "SKU-A", "Sữa A", VarianceFixture.Wh1, "WH1", "Kho 1", "UNASSIGNED", null, 5));
        f.Scheduled.Add(new(VarianceFixture.Day, VarianceFixture.Product, "SKU-A", "Sữa A", VarianceFixture.Wh1, "WH1", "Kho 1", "B", null, 10));
        var result = f.Build();
        Assert.Equal(new[] { new ProductionVarianceLineOption("A", "Dây chuyền SX A"),
            new ProductionVarianceLineOption("B", "Dây chuyền B"), new ProductionVarianceLineOption("UNASSIGNED", "Chưa xếp line / V1") }, result.AvailableLines);
        Assert.Equal(new[] { "A", "B", "UNASSIGNED" }, result.ByLine.Select(r => r.ProductionLine));
        Assert.Equal(new[] { "A", "B", "UNASSIGNED" }, result.LineSummaries.Select(r => r.ProductionLine));
    }

    [Fact, Trait("CaseId", "VAR-BUILD-07"), Trait("Classification", "A")]
    public void Unavailable_factory_data_is_not_presented_as_zero_actual_production()
    {
        var f = new VarianceFixture();
        var result = f.Build(available: false, notes: ["Factory offline"]);
        Assert.False(result.FactoryAvailable); Assert.Equal(100, result.Summary.ScheduledCartons);
        Assert.Equal(new ProductionVarianceSummary(100, null, null, null, null, null, null, null, null, null, null, null, null), result.Summary);
        var sku = Assert.Single(result.BySku); Assert.Equal("unavailable", sku.Status);
        Assert.Null(sku.ActualScheduledCartons); Assert.Null(sku.ActualSupplementalCartons); Assert.Null(sku.ActualTotalCartons);
        Assert.Null(sku.VarianceCartons); Assert.Null(sku.FulfillmentPercent);
        Assert.All(result.ByWarehouse, row => { Assert.Equal("unavailable", row.Status); Assert.Null(row.ReceivedTotalCartons); Assert.Null(row.WarehouseVarianceCartons); });
        Assert.Equal(new[] { "Factory offline" }, result.Notes);
    }

    [Fact, Trait("CaseId", "VAR-BUILD-08"), Trait("Classification", "A")]
    public void An_invalid_period_is_rejected_before_aggregation()
    {
        var error = Assert.Throws<ReportOperationException>(() => new VarianceFixture().Build(new(new(2027, 1, 11), new(2027, 1, 10))));
        Assert.Equal("validation_error", error.Code); Assert.Equal("Chọn khoảng ngày hợp lệ, tối đa 366 ngày.", error.Message);
    }

    [Fact, Trait("CaseId", "VAR-BUILD-09"), Trait("Classification", "B")]
    public void An_available_but_empty_report_has_zero_counts_and_no_percentage()
    {
        var f = new VarianceFixture(); f.Scheduled.Clear(); f.Lines.Clear(); f.WarehouseActuals.Clear();
        var result = f.Build();
        Assert.Equal(new ProductionVarianceSummary(0, 0, 0, 0, 0, null, 0, 0, 0, 0, 0, 0, 0), result.Summary);
        Assert.Empty(result.BySku); Assert.Empty(result.ByDate); Assert.Empty(result.ByLine); Assert.Empty(result.LineSummaries);
        Assert.Empty(result.ByWarehouse); Assert.Empty(result.AvailableLines); Assert.Empty(result.Notes);
    }

    [Fact, Trait("CaseId", "VAR-BUILD-10"), Trait("Classification", "B")]
    public void Production_without_a_schedule_has_no_fulfillment_denominator_or_assigned_warehouse()
    {
        var f = new VarianceFixture(); f.Scheduled.Clear(); f.Lines.Clear(); f.WarehouseActuals.Clear(); f.AddUnscheduled();
        var result = f.Build();
        Assert.Equal(new ProductionVarianceSummary(0, 0, 12, 12, 0, null, 0, 0, 12, 0, 0, 0, 1), result.Summary);
        var row = Assert.Single(result.BySku); Assert.Equal(VarianceFixture.OtherProduct, row.ProductId);
        Assert.Equal("unscheduled", row.Status); Assert.Equal(12, row.ActualSupplementalCartons);
        Assert.Null(row.FulfillmentPercent); Assert.Equal(0, row.VarianceCartons); Assert.Empty(result.ByWarehouse);
    }

}

internal sealed class VarianceFixture
{
    internal static readonly DateOnly Day = new(2027, 1, 10);
    internal static readonly Guid Product = Guid.Parse("81000000-0000-0000-0000-000000000001");
    internal static readonly Guid OtherProduct = Guid.Parse("81000000-0000-0000-0000-000000000002");
    internal static readonly Guid Wh1 = Guid.Parse("82000000-0000-0000-0000-000000000001");
    internal static readonly Guid Wh2 = Guid.Parse("82000000-0000-0000-0000-000000000002");
    internal List<ScheduledVarianceSlice> Scheduled { get; } = [
        new(Day, Product, "SKU-A", "Sữa A", Wh1, "WH1", "Kho 1", "A", "Line A", 60),
        new(Day, Product, "SKU-A", "Sữa A", Wh2, "WH2", "Kho 2", "A", "Line A", 40)];
    internal List<FactoryProductionActualLineRow> Lines { get; } = [
        new(Day, "A", "Dây chuyền SX A", Product, "SKU-A", "Sữa A", 1, 2, 80, 50, 30, 40, 60)];
    internal List<FactoryProductionActualWarehouseRow> WarehouseActuals { get; } = [
        new(Day, "A", Product, "SKU-A", "Sữa A", Wh1, 50, 20, 30, 10),
        new(Day, "A", Product, "SKU-A", "Sữa A", Wh2, 20, 10, 20, 0)];
    internal void AddUnscheduled() => Lines.Add(new(Day, "B", "Line B", OtherProduct, "SKU-B", "Sữa B", 1, 1, 0, 12, 12, 0, 0));
    internal ProductionVarianceReportResult Build(ProductionVarianceReportQuery? query = null, bool available = true, IReadOnlyList<string>? notes = null) =>
        ProductionVarianceReportBuilder.Build(query ?? new(Day, Day), Scheduled,
            new(Day, Day, Lines.ToArray(), WarehouseActuals.ToArray()), available,
            new Dictionary<Guid, WarehouseLookupRow> { [Wh1] = new(Wh1, "WH1", "Kho 1"), [Wh2] = new(Wh2, "WH2", "Kho 2") }, notes ?? []);
}
