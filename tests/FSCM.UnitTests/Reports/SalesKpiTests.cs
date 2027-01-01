using FSCM.Application.Features.Reports;
using FSCM.Domain.Authorization;
namespace FSCM.UnitTests.Reports;

[Trait("ProductionMethod", "ReportService.GetSalesKpiAsync(SalesKpiQuery query, Guid actorUserId, string actorRole, CancellationToken cancellationToken)")]
public sealed class SalesKpiTests
{
    [Fact, Trait("CaseId", "SALES-KPI-01"), Trait("Classification", "N")]
    public async Task Metrics_use_distinct_retailers_adjusted_revenue_and_weighted_scores()
    {
        using var f = new ReportCaseFixture(); f.SeedKpi(); var result = await f.Kpi(); f.KpiResult(result); Assert.Equal("All", result.Scope); Assert.Null(f.Store.RequestedUser); Assert.Null(f.Store.RequestedGroups);
        Assert.Equal(new[] { "Configuration", "Orders" }, f.Store.Calls);
        Assert.Collection(Assert.Single(result.Entries).Orders,
            o => Assert.Equal(new SalesKpiOrderResult(Guid.Parse("c3000000-0000-0000-0000-000000000012"), "SO-02", ReportCaseFixture.Retailer, "10005000", "Shop", new(2027, 1, 20), 240, 20, 220, 20, 200), o),
            o => Assert.Equal(new SalesKpiOrderResult(Guid.Parse("c3000000-0000-0000-0000-000000000011"), "SO-01", ReportCaseFixture.Retailer, "10005000", "Shop", new(2027, 1, 10), 120, 10, 110, 10, 100), o));
    }
    [Fact, Trait("CaseId", "SALES-KPI-02"), Trait("Classification", "N")]
    public async Task Sales_role_forces_the_current_user_filter_even_without_an_explicit_user()
    {
        using var f = new ReportCaseFixture(); f.SeedKpi(); f.Store.Kpi.Add(f.Store.Kpi[0] with { OrderId = Guid.Parse("c3000000-0000-0000-0000-000000000013"), OrderCode = "SO-03", SalesUserId = ReportCaseFixture.Other, SalesUserName = "Binh" });
        var result = await f.Kpi(SystemRoles.Sales); f.KpiResult(result); Assert.Equal("OwnGroup", result.Scope); Assert.Equal(ReportCaseFixture.Actor, f.Store.RequestedUser); Assert.Equal(new[] { ReportCaseFixture.Group }, f.Store.RequestedGroups); Assert.Equal(new[] { "Groups", "Configuration", "Orders" }, f.Store.Calls);
    }
    [Fact, Trait("CaseId", "SALES-KPI-03"), Trait("Classification", "N")]
    public async Task Above_target_completion_is_retained_but_its_weighted_contribution_is_capped()
    { using var f = new ReportCaseFixture(); f.SeedKpi(); f.Configuration(orders: 1); f.KpiResult(await f.Kpi(), score: .75m, successfulCompletion: 2, successfulScore: .25m, successfulTarget: 1); }
    [Fact, Trait("CaseId", "SALES-KPI-04"), Trait("Classification", "N")]
    public async Task Promotion_ratio_below_the_allowed_maximum_receives_full_inverse_score()
    { using var f = new ReportCaseFixture(); f.SeedKpi(); f.Configuration(promotionMaximum: .2m); f.KpiResult(await f.Kpi(), score: .75m, promotionCompletion: 1, promotionScore: .25m, promotionTarget: .2m); }
    [Fact, Trait("CaseId", "SALES-KPI-05"), Trait("Classification", "A")]
    public async Task Sales_cannot_request_another_users_KPI()
    { using var f = new ReportCaseFixture(); await f.Error(() => f.Kpi(SystemRoles.Sales, ReportCaseFixture.Other), "forbidden", "Sales users can only view their own KPI."); Assert.Equal("Groups", Assert.Single(f.Store.Calls)); }
    [Fact, Trait("CaseId", "SALES-KPI-06"), Trait("Classification", "A")]
    public async Task Missing_configuration_is_rejected_before_reading_recognized_orders()
    { using var f = new ReportCaseFixture(); f.Store.Configuration = null; await f.Error(() => f.Kpi(), "validation_error", "Sales KPI configuration is missing."); Assert.Equal("Configuration", Assert.Single(f.Store.Calls)); }
    [Fact, Trait("CaseId", "SALES-KPI-07"), Trait("Classification", "A")]
    public async Task Saved_array_instead_of_a_KPI_object_is_wrapped_as_a_validation_error()
    { using var f = new ReportCaseFixture(); f.Store.Configuration = new("[]", 7, ReportCaseFixture.At.AddMonths(-1)); await f.Error(() => f.Kpi(), "validation_error", "Sales KPI configuration is invalid."); Assert.Equal("Configuration", Assert.Single(f.Store.Calls)); }
    [Fact, Trait("CaseId", "SALES-KPI-08"), Trait("Classification", "B")]
    public async Task No_recognized_orders_does_not_synthesize_zero_target_entries()
    { using var f = new ReportCaseFixture(); var result = await f.Kpi(); Assert.Empty(result.Entries); Assert.Equal("All", result.Scope); Assert.Equal(7, result.ConfigurationVersion); Assert.Equal(ReportCaseFixture.From, result.FromDate); Assert.Equal(ReportCaseFixture.To, result.ToDate); Assert.Equal(new[] { "Configuration", "Orders" }, f.Store.Calls); f.Tokens(); }
    [Fact, Trait("CaseId", "SALES-KPI-09"), Trait("Classification", "B")]
    public async Task Zero_recognized_revenue_produces_zero_ratio_and_full_inverse_score()
    {
        using var f = new ReportCaseFixture(); f.SeedKpi(); f.Store.Kpi[0] = f.Store.Kpi[0] with { RecognizedRevenue = 0, ApprovedAdjustmentAmount = 110 }; f.Store.Kpi[1] = f.Store.Kpi[1] with { RecognizedRevenue = 0, ApprovedAdjustmentAmount = 220 };
        f.KpiResult(await f.Kpi(), score: .75m, revenue: 0, promotionActual: 0, promotionCompletion: 1, promotionScore: .25m);
    }
    [Fact, Trait("CaseId", "SALES-KPI-10"), Trait("Classification", "B")]
    public async Task Retailer_created_exactly_at_period_start_counts_once_as_new()
    {
        using var f = new ReportCaseFixture(); f.SeedKpi(); f.Store.Kpi[0] = f.Store.Kpi[0] with { RetailerCreatedDate = ReportCaseFixture.From }; f.Store.Kpi[1] = f.Store.Kpi[1] with { RetailerCreatedDate = ReportCaseFixture.From };
        f.KpiResult(await f.Kpi());
    }
}
