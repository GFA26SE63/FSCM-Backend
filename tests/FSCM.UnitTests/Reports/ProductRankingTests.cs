using FSCM.Application.Features.Reports;
using FSCM.Domain.Authorization;
namespace FSCM.UnitTests.Reports;

[Trait("ProductionMethod", "ReportService.GetProductRankingAsync(ProductRankingQuery query, Guid actorUserId, string actorRole, CancellationToken cancellationToken)")]
public sealed class ProductRankingTests
{
    private static ProductSalesRow Row(Guid id, string sku, decimal quantity, decimal revenue) => new(id, sku, "Milk", quantity, revenue, "Dairy", 2, revenue + 20, 20);
    private static void Ranked(ReportCaseFixture f, ProductRankingResult result, string criterion, params ProductSalesRow[] expected)
    {
        Assert.Equal(ReportCaseFixture.From, result.FromDate); Assert.Equal(ReportCaseFixture.To, result.ToDate); Assert.Equal(criterion, result.Criterion); Assert.Equal("All", result.Scope); Assert.Equal("carton", result.QuantityUnit);
        Assert.Equal("Delivered orders recognized on Payment.DeliveredDate, otherwise ServerReceivedAt in Asia/Ho_Chi_Minh; approved allocation fragment net amounts, with approved order adjustments allocated proportionally by product.", result.RecognitionRule);
        var actual = result.Entries.ToArray(); Assert.Equal(expected.Length, actual.Length);
        for (var i = 0; i < expected.Length; i++)
        { var r = expected[i]; Assert.Equal(new ProductRankingEntryResult(i + 1, r.ProductId, r.Sku, r.ProductName, r.NormalizedSoldQuantity, "carton", r.AdjustedNetRevenue, r.CategoryName, r.OrderCount, r.GrossRevenue, r.DiscountAmount), actual[i]); }
        Assert.Equal("Products", Assert.Single(f.Store.Calls)); Assert.Null(f.Store.RequestedGroups); f.Tokens();
    }
    [Fact, Trait("CaseId", "PRODUCT-RANKING-01"), Trait("Classification", "N")]
    public async Task Quantity_ranking_prioritizes_quantity_over_higher_revenue()
    { using var f = new ReportCaseFixture(); var low = Row(ReportCaseFixture.Actor, "SKU001", 1, 500); var high = Row(ReportCaseFixture.Other, "SKU002", 10, 200); f.Store.Products.AddRange([low, high]); Ranked(f, await f.Products(), "Quantity", high, low); }
    [Fact, Trait("CaseId", "PRODUCT-RANKING-02"), Trait("Classification", "N")]
    public async Task Revenue_ranking_uses_quantity_to_break_equal_revenue()
    { using var f = new ReportCaseFixture(); var low = Row(ReportCaseFixture.Actor, "SKU001", 1, 200); var high = Row(ReportCaseFixture.Other, "SKU002", 10, 200); f.Store.Products.AddRange([low, high]); Ranked(f, await f.Products("Revenue"), "Revenue", high, low); }
    [Fact, Trait("CaseId", "PRODUCT-RANKING-03"), Trait("Classification", "N")]
    public async Task Equal_metrics_use_SKU_order()
    { using var f = new ReportCaseFixture(); var b = Row(ReportCaseFixture.Actor, "SKU002", 10, 200); var a = Row(ReportCaseFixture.Other, "SKU001", 10, 200); f.Store.Products.AddRange([b, a]); Ranked(f, await f.Products(), "Quantity", a, b); }
    [Fact, Trait("CaseId", "PRODUCT-RANKING-04"), Trait("Classification", "N")]
    public async Task Revenue_ranking_prioritizes_revenue_over_higher_quantity()
    { using var f = new ReportCaseFixture(); var low = Row(ReportCaseFixture.Actor, "SKU001", 100, 10); var high = Row(ReportCaseFixture.Other, "SKU002", 1, 200); f.Store.Products.AddRange([low, high]); Ranked(f, await f.Products("Revenue"), "Revenue", high, low); }
    [Fact, Trait("CaseId", "PRODUCT-RANKING-05"), Trait("Classification", "A")]
    public async Task Unsupported_criterion_is_rejected_before_scope_or_aggregate_reads()
    { using var f = new ReportCaseFixture(); await f.Error(() => f.Products("Profit"), "validation_error", "Criterion must be Quantity or Revenue."); Assert.Empty(f.Store.Calls); }
    [Fact, Trait("CaseId", "PRODUCT-RANKING-06"), Trait("Classification", "A")]
    public async Task Reversed_dates_are_rejected_before_aggregate_reads()
    { using var f = new ReportCaseFixture(); await f.Error(() => f.Products(from: ReportCaseFixture.To, to: ReportCaseFixture.From), "validation_error", "The end date cannot be before the start date."); Assert.Empty(f.Store.Calls); }
    [Fact, Trait("CaseId", "PRODUCT-RANKING-07"), Trait("Classification", "A")]
    public async Task User_without_active_groups_cannot_read_product_ranking()
    { using var f = new ReportCaseFixture(); f.Store.Memberships = []; await f.Error(() => f.Products(role: SystemRoles.Sales), "forbidden", "You are not an active member of any sales group."); Assert.Equal("Groups", Assert.Single(f.Store.Calls)); }
    [Fact, Trait("CaseId", "PRODUCT-RANKING-08"), Trait("Classification", "B")]
    public async Task Empty_aggregate_returns_an_empty_ranked_collection()
    { using var f = new ReportCaseFixture(); Ranked(f, await f.Products(), "Quantity"); }
    [Fact, Trait("CaseId", "PRODUCT-RANKING-09"), Trait("Classification", "B")]
    public async Task Single_product_with_zero_quantity_and_revenue_is_retained()
    { using var f = new ReportCaseFixture(); var row = Row(ReportCaseFixture.Actor, "SKU001", 0, 0); f.Store.Products.Add(row); Ranked(f, await f.Products(), "Quantity", row); }
    [Fact, Trait("CaseId", "PRODUCT-RANKING-10"), Trait("Classification", "B")]
    public async Task Start_one_day_after_local_today_is_rejected()
    { using var f = new ReportCaseFixture(); await f.Error(() => f.Products(from: new(2027, 2, 2), to: new(2027, 2, 2)), "validation_error", "The period cannot start in the future."); Assert.Empty(f.Store.Calls); }
}
