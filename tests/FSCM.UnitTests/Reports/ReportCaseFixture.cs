using System.Text.Json;
using FSCM.Application.Features.Reports;
using FSCM.Domain.Authorization;
namespace FSCM.UnitTests.Reports;

internal sealed class ReportCaseFixture : IDisposable
{
    internal static readonly Guid Actor = Guid.Parse("c3000000-0000-0000-0000-000000000001");
    internal static readonly Guid Other = Guid.Parse("c3000000-0000-0000-0000-000000000002");
    internal static readonly Guid Group = Guid.Parse("c3000000-0000-0000-0000-000000000003");
    internal static readonly Guid Region = Guid.Parse("c3000000-0000-0000-0000-000000000004");
    internal static readonly Guid Retailer = Guid.Parse("c3000000-0000-0000-0000-000000000005");
    internal static readonly DateOnly From = new(2027, 1, 1), To = new(2027, 1, 31);
    internal static readonly DateTimeOffset At = new(2027, 1, 31, 18, 0, 0, TimeSpan.Zero);
    private readonly CancellationTokenSource cancellation = new();
    internal CancellationToken Token => cancellation.Token;
    internal ReportCaseStore Store { get; } = new();
    internal ReportService Service => new(Store, new Clock());
    internal ReportCaseFixture() { Configuration(); }
    internal void Configuration(decimal orders = 4, decimal promotionMaximum = .05m)
        => Store.Configuration = new(JsonSerializer.Serialize(new { successfulOrdersTarget = orders, retailersServedTarget = 2, newRetailersTarget = 1,
            promotionRevenueRatioMaximum = promotionMaximum, successfulOrdersWeight = .25m, retailersServedWeight = .25m, newRetailersWeight = .25m, promotionRevenueRatioWeight = .25m }), 7, At.AddMonths(-1));
    internal Task<SalesRankingResult> Sales(string role = SystemRoles.Admin, Guid? group = null, DateOnly? from = null, DateOnly? to = null)
        => Service.GetSalesRankingAsync(new(from ?? From, to ?? To, group), Actor, role, Token);
    internal Task<ProductRankingResult> Products(string criterion = "Quantity", string role = SystemRoles.Admin, DateOnly? from = null, DateOnly? to = null)
        => Service.GetProductRankingAsync(new(from ?? From, to ?? To, criterion, null), Actor, role, Token);
    internal Task<SalesKpiResult> Kpi(string role = SystemRoles.Admin, Guid? user = null)
        => Service.GetSalesKpiAsync(new(From, To, null, user), Actor, role, Token);
    internal void SeedKpi()
    {
        Store.Kpi.Add(new(Guid.Parse("c3000000-0000-0000-0000-000000000011"), "SO-01", Retailer, "10005000", "Shop", Actor, "An", Group, "SG01", "South team", Region, new(2027, 1, 10), new(2027, 1, 5), 120, 10, 110, 10, 100));
        Store.Kpi.Add(new(Guid.Parse("c3000000-0000-0000-0000-000000000012"), "SO-02", Retailer, "10005000", "Shop", Actor, "An", Group, "SG01", "South team", Region, new(2027, 1, 20), new(2027, 1, 5), 240, 20, 220, 20, 200));
    }
    internal void KpiResult(SalesKpiResult result, decimal score = .625m, decimal revenue = 300, decimal successfulCompletion = .5m, decimal successfulScore = .125m, decimal promotionActual = .1m, decimal promotionCompletion = .5m, decimal promotionScore = .125m, decimal promotionTarget = .05m, decimal successfulTarget = 4)
    {
        Assert.Equal(From, result.FromDate); Assert.Equal(To, result.ToDate); Assert.Equal(7, result.ConfigurationVersion); Assert.Equal(At.AddMonths(-1), result.ConfigurationEffectiveFrom);
        Assert.Equal("Delivered order; Payment.DeliveredDate, otherwise ServerReceivedAt in Asia/Ho_Chi_Minh; Payment.AdjustedAmount, otherwise Order.FinalAmount.", result.RecognitionRule);
        var entry = Assert.Single(result.Entries); Assert.Equal(Actor, entry.SalesUserId); Assert.Equal("An", entry.SalesUserName); Assert.Equal(Group, entry.SalesGroupId); Assert.Equal("SG01", entry.SalesGroupCode); Assert.Equal("South team", entry.SalesGroupName); Assert.Equal(Region, entry.RegionId); Assert.Equal(score, entry.OverallCompletionRate); Assert.Equal(revenue, entry.RecognizedRevenue);
        Assert.Collection(entry.Metrics,
            m => Assert.Equal(new SalesKpiMetricResult("successfulOrders", "Đơn thành công", successfulTarget, 2, successfulCompletion, .25m, successfulScore, "order"), m),
            m => Assert.Equal(new SalesKpiMetricResult("retailersServed", "Điểm bán đã phục vụ", 2, 1, .5m, .25m, .125m, "retailer"), m),
            m => Assert.Equal(new SalesKpiMetricResult("newRetailers", "Điểm bán mới", 1, 1, 1, .25m, .25m, "retailer"), m),
            m => Assert.Equal(new SalesKpiMetricResult("promotionRevenueRatio", "Tỷ lệ khuyến mãi trên doanh thu", promotionTarget, promotionActual, promotionCompletion, .25m, promotionScore, "ratio"), m));
        Assert.Equal(new[] { "SO-02", "SO-01" }, entry.Orders.Select(x => x.OrderCode)); Tokens();
    }
    internal async Task Error(Func<Task> action, string code, string message)
    { var error = await Assert.ThrowsAsync<ReportOperationException>(action); Assert.Equal(code, error.Code); Assert.Equal(message, error.Message); Tokens(); }
    internal void Tokens() => Assert.All(Store.Tokens, token => Assert.Equal(Token, token));
    public void Dispose() => cancellation.Dispose();
    private sealed class Clock : TimeProvider { public override DateTimeOffset GetUtcNow() => At; }
}

internal sealed class ReportCaseStore : IReportStore
{
    internal List<SalesRevenueRow> Sales { get; } = [];
    internal List<ProductSalesRow> Products { get; } = [];
    internal List<SalesKpiOrderRow> Kpi { get; } = [];
    internal Guid[] Memberships = [ReportCaseFixture.Group];
    internal SalesKpiConfigurationRow? Configuration;
    internal List<string> Calls { get; } = [];
    internal List<CancellationToken> Tokens { get; } = [];
    internal IReadOnlyCollection<Guid>? RequestedGroups;
    internal Guid? RequestedUser;
    private void Call(string name, CancellationToken ct) { Calls.Add(name); Tokens.Add(ct); }
    private void Period(DateOnly from, DateOnly to, IReadOnlyCollection<Guid>? groups) { Assert.True(to >= from); RequestedGroups = groups; }
    public Task<IReadOnlyCollection<Guid>> ListActiveGroupIdsAsync(Guid user, CancellationToken ct)
    { Assert.Equal(ReportCaseFixture.Actor, user); Call("Groups", ct); return Task.FromResult<IReadOnlyCollection<Guid>>(Memberships); }
    public Task<bool> IsActiveGroupMemberAsync(Guid user, Guid group, CancellationToken ct) => throw new InvalidOperationException("Service reads membership list, not this predicate.");
    public Task<IReadOnlyCollection<SalesRevenueRow>> AggregateSalesRevenueAsync(DateOnly from, DateOnly to, IReadOnlyCollection<Guid>? groups, CancellationToken ct)
    { Period(from, to, groups); Call("Sales", ct); return Task.FromResult<IReadOnlyCollection<SalesRevenueRow>>(Sales.Where(r => groups is null || groups.Contains(r.SalesGroupId)).ToArray()); }
    public Task<IReadOnlyCollection<ProductSalesRow>> AggregateProductSalesAsync(DateOnly from, DateOnly to, IReadOnlyCollection<Guid>? groups, CancellationToken ct)
    { Period(from, to, groups); Call("Products", ct); return Task.FromResult<IReadOnlyCollection<ProductSalesRow>>(Products.ToArray()); }
    public Task<IReadOnlyCollection<SalesKpiOrderRow>> ListRecognizedOrdersAsync(DateOnly from, DateOnly to, IReadOnlyCollection<Guid>? groups, Guid? user, CancellationToken ct)
    { Period(from, to, groups); RequestedUser = user; Call("Orders", ct); return Task.FromResult<IReadOnlyCollection<SalesKpiOrderRow>>(Kpi.Where(r => r.RecognitionDate >= from && r.RecognitionDate <= to && (groups is null || groups.Contains(r.SalesGroupId)) && (!user.HasValue || r.SalesUserId == user)).ToArray()); }
    public Task<SalesKpiConfigurationRow?> FindSalesKpiConfigurationAsync(DateOnly end, CancellationToken ct)
    { Assert.Equal(ReportCaseFixture.To, end); Call("Configuration", ct); return Task.FromResult(Configuration); }
}
