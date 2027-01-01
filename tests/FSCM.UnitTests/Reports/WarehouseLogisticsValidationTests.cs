using FSCM.Application.Features.Reports;
namespace FSCM.UnitTests.Reports;

// Partial: a successful void validator has no observable value/state/interaction beyond no-throw.
[Trait("ProductionMethod", "WarehouseLogisticsReportBuilder.Validate(WarehouseLogisticsReportQuery query)")]
public sealed class WarehouseLogisticsValidationTests
{
    private static WarehouseLogisticsReportQuery Query => new(new(2027, 1, 1), new(2027, 1, 31));
    private static void Invalid(WarehouseLogisticsReportQuery query, string message)
    { var error = Assert.Throws<ReportOperationException>(() => WarehouseLogisticsReportBuilder.Validate(query)); Assert.Equal("validation_error", error.Code); Assert.Equal(message, error.Message); }
    [Fact, Trait("CaseId", "LOGISTICS-VALIDATE-01"), Trait("Classification", "A")]
    public void Reversed_dates_are_rejected() => Invalid(Query with { ToDate = new(2026, 12, 31) }, "Select a valid reporting period of at most 367 days.");
    [Fact, Trait("CaseId", "LOGISTICS-VALIDATE-02"), Trait("Classification", "A")]
    public void Missing_start_date_is_rejected() => Invalid(Query with { FromDate = default }, "Select a valid reporting period of at most 367 days.");
    [Fact, Trait("CaseId", "LOGISTICS-VALIDATE-03"), Trait("Classification", "A")]
    public void Missing_end_date_is_rejected() => Invalid(Query with { ToDate = default }, "Select a valid reporting period of at most 367 days.");
    [Fact, Trait("CaseId", "LOGISTICS-VALIDATE-04"), Trait("Classification", "B")]
    public void One_day_over_the_367_day_inclusive_limit_is_rejected() => Invalid(Query with { FromDate = new(2026, 1, 1), ToDate = new(2027, 1, 3) }, "Select a valid reporting period of at most 367 days.");
    [Theory, InlineData("LOGISTICS-VALIDATE-05", 0), InlineData("LOGISTICS-VALIDATE-06", 51), Trait("Classification", "B")]
    public void Top_outside_the_supported_endpoints_is_rejected(string caseId, int top) => Invalid(Query with { Top = top }, "Top must be between 1 and 50.");
    [Fact, Trait("CaseId", "LOGISTICS-VALIDATE-07"), Trait("Classification", "B")]
    public void More_than_50_warehouse_selections_are_rejected() => Invalid(Query with { WarehouseIds = Enumerable.Range(1, 51).Select(i => new Guid(i, 0, 0, new byte[8])).ToArray() }, "Select at most 50 warehouses.");
    [Fact, Trait("CaseId", "LOGISTICS-VALIDATE-08"), Trait("Classification", "B")]
    public void Calendar_maximum_end_date_is_rejected() => Invalid(Query with { FromDate = DateOnly.MaxValue.AddDays(-1), ToDate = DateOnly.MaxValue }, "Select a valid reporting period of at most 367 days.");
}
