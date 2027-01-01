using FSCM.Application.Features.Reports;
using FSCM.Domain.Authorization;
namespace FSCM.UnitTests.Reports;
[Trait("ProductionMethod", "BusinessReportService.Loyalty(LoyaltyReportQuery query, Guid actorId, string actorRole, CancellationToken ct)")]
public sealed class LoyaltyBusinessReportTests
{
    private static LoyaltyReportQuery Query() => new(new(2027, 1, 1), new(2027, 1, 31), RegionId: BusinessReportStoreSpy.Region);
    private static async Task Read(LoyaltyReportQuery query)
    {
        using var token = new CancellationTokenSource(); var store = new BusinessReportStoreSpy();
        var result = await new BusinessReportService(store).Loyalty(query, BusinessReportStoreSpy.Actor, SystemRoles.Operator, token.Token);
        Assert.Equal(("Loyalty", (object)query, BusinessReportStoreSpy.Actor, SystemRoles.Operator, token.Token), Assert.Single(store.Calls));
        Assert.Equal("Provider scope", result.Scope); Assert.Equal("Provider note", Assert.Single(result.Notes)); Assert.Equal(0m, result.Summary.CurrentAvailablePoints);
        Assert.Equal(query.FromDate, result.FromDate); Assert.Equal(query.ToDate, result.ToDate);
        Assert.Equal(query.Tab, result.Tab);
        Assert.Empty(result.Redemptions.Items); Assert.Equal(0, result.Redemptions.TotalCount); Assert.Equal(query.Page, result.Redemptions.Page); Assert.Equal(query.PageSize, result.Redemptions.PageSize);
        Assert.Empty(result.Ledger.Items); Assert.Equal(0, result.Ledger.TotalCount); Assert.Equal(query.Page, result.Ledger.Page); Assert.Equal(query.PageSize, result.Ledger.PageSize);
        Assert.Empty(result.Balances.Items); Assert.Equal(0, result.Balances.TotalCount); Assert.Equal(query.Page, result.Balances.Page); Assert.Equal(query.PageSize, result.Balances.PageSize);
    }
    private static async Task Invalid(LoyaltyReportQuery query, string message)
    {
        using var token = new CancellationTokenSource(); var store = new BusinessReportStoreSpy();
        var error = await Assert.ThrowsAsync<ReportOperationException>(async () => await new BusinessReportService(store).Loyalty(query, BusinessReportStoreSpy.Actor, SystemRoles.Operator, token.Token));
        Assert.Equal("validation_error", error.Code); Assert.Equal(message, error.Message); Assert.Empty(store.Calls);
    }
    [Fact, Trait("CaseId", "BUSINESS-LOYALTY-01"), Trait("Classification", "N")]
    public async Task Valid_query_and_scope_are_forwarded_with_the_concrete_provider_result()
    { await Read(Query()); }
    [Fact, Trait("CaseId", "BUSINESS-LOYALTY-02"), Trait("Classification", "A")]
    public async Task Provider_failure_is_propagated_with_the_original_query()
    { using var token = new CancellationTokenSource(); var error = new IOException("report unavailable"); var store = new BusinessReportStoreSpy { Failure = error }; var query = Query();
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(async () => await new BusinessReportService(store).Loyalty(query, BusinessReportStoreSpy.Actor, SystemRoles.Operator, token.Token)));
        Assert.Equal(("Loyalty", (object)query, BusinessReportStoreSpy.Actor, SystemRoles.Operator, token.Token), Assert.Single(store.Calls)); }
    [Fact, Trait("CaseId", "BUSINESS-LOYALTY-03"), Trait("Classification", "A")]
    public async Task Reversed_period_is_rejected_before_provider_access()
    { await Invalid(Query() with { FromDate = new(2027, 1, 31), ToDate = new(2027, 1, 1) }, "Select a valid reporting period of at most 367 days."); }
    [Fact, Trait("CaseId", "BUSINESS-LOYALTY-04"), Trait("Classification", "A")]
    public async Task Default_start_date_is_rejected()
    { await Invalid(Query() with { FromDate = default }, "Select a valid reporting period of at most 367 days."); }
    [Fact, Trait("CaseId", "BUSINESS-LOYALTY-05"), Trait("Classification", "A")]
    public async Task Unsupported_report_branch_is_rejected()
    { await Invalid(Query() with { Tab = "unsupported" }, "Tab must be redemptions, ledger, or balances."); }
    [Fact, Trait("CaseId", "BUSINESS-LOYALTY-06"), Trait("Classification", "B")]
    public async Task Maximum_367_day_inclusive_period_is_accepted()
    { await Read(Query() with { FromDate = new(2026, 1, 1), ToDate = new(2027, 1, 2) }); }
    [Fact, Trait("CaseId", "BUSINESS-LOYALTY-07"), Trait("Classification", "B")]
    public async Task One_day_beyond_the_period_limit_is_rejected()
    { await Invalid(Query() with { FromDate = new(2026, 1, 1), ToDate = new(2027, 1, 3) }, "Select a valid reporting period of at most 367 days."); }
    [Fact, Trait("CaseId", "BUSINESS-LOYALTY-08"), Trait("Classification", "B")]
    public async Task Maximum_page_size_200_is_forwarded()
    { await Read(Query() with { Page = 7, PageSize = 200 }); }
    [Fact, Trait("CaseId", "BUSINESS-LOYALTY-09"), Trait("Classification", "B")]
    public async Task Page_zero_is_rejected()
    { await Invalid(Query() with { Page = 0 }, "Page must be positive; page size must be between 1 and 200."); }
    [Fact, Trait("CaseId", "BUSINESS-LOYALTY-10"), Trait("Classification", "B")]
    public async Task Maximum_page_number_is_forwarded_without_clamping()
    { await Read(Query() with { Page = 1_000_000 }); }
}
