using System.Globalization;
using FSCM.Application.Features.Inventory;
using FSCM.Application.Features.ProductionPlanning;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.ProductionPlanning;

internal sealed class ForecastScheduleFixture : IDisposable
{
    // Equal IDs across independent entity types are valid fixture keys; their hash XOR is zero,
    // making the distribution phase deterministic without using the production calculation as an oracle.
    internal static readonly Guid Pair = Guid.Parse("11111111-1111-1111-1111-111111111111");
    internal static readonly Guid Other = Guid.Parse("22222222-2222-2222-2222-222222222222");
    internal static readonly Guid PlanId = Guid.Parse("33333333-3333-3333-3333-333333333333");
    internal static readonly DateOnly February = new(2027, 2, 1);
    internal static readonly DateOnly Today = new(2027, 1, 31);
    internal static readonly DateOnly History = new(2026, 11, 1);
    private readonly CultureInfo previous = CultureInfo.CurrentCulture;
    internal ForecastScheduleFixture() => CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
    internal static ProductionPlan Plan(DateOnly? start = null, DateOnly? end = null) => new()
    { Id = PlanId, Period = "month", StartDate = start ?? February, EndDate = end ?? new(2027, 2, 28), HistoryStart = History, HistoryEnd = new(2026, 11, 30) };
    internal static ProductionDemand Demand(decimal amount = 56m) => new(History, Pair, "SKU001", "Milk", Pair, "WH-A", "Warehouse A", 1, amount);
    internal static ProductionPlanLine Line(Guid? pair = null) => new()
    {
        PlanId = PlanId, Month = February, HistoryMonth = History, ProductId = pair ?? Pair, WarehouseId = pair ?? Pair,
        Sku = "SKU001", ProductName = "Milk", WarehouseCode = "WH-A", WarehouseName = "Warehouse A",
        OrderCount = 1, OrderedCartons = 28m, SuggestedCartons = 28, PlannedCartons = 28, DailyCartons = Enumerable.Repeat(1, 28).ToArray(),
        SourceOrdersJson = null, AnalysisJson = null, PublishedCartons = 28, TransitDays = 2
    };
    internal static ProductionChange Change(int quantity, Guid? pair = null) => new(February, pair ?? Pair, pair ?? Pair, quantity);
    internal static void Built(ProductionPlanLine line, decimal ordered, int suggested, int[] daily, DateOnly? month = null, string? source = null, bool captured = false)
    {
        Assert.Equal(PlanId, line.PlanId); Assert.Equal(month ?? February, line.Month); Assert.Equal(History, line.HistoryMonth); Assert.Equal(Pair, line.ProductId); Assert.Equal(Pair, line.WarehouseId);
        Assert.Equal("SKU001", line.Sku); Assert.Equal("Milk", line.ProductName); Assert.Equal("WH-A", line.WarehouseCode); Assert.Equal("Warehouse A", line.WarehouseName);
        Assert.Equal(ordered == 0m ? 0 : 1, line.OrderCount); Assert.Equal(ordered, line.OrderedCartons); Assert.Equal(suggested, line.SuggestedCartons); Assert.Equal(suggested, line.PlannedCartons);
        Assert.Equal(daily, line.DailyCartons); Assert.Equal(suggested, line.DailyCartons.Sum());
        if (captured) Assert.NotNull(line.SourceOrdersJson); else Assert.Equal(source, line.SourceOrdersJson);
        Assert.Null(line.PreviousCartons); Assert.Null(line.PublishedCartons); Assert.Null(line.ModifiedAt); Assert.Null(line.ModifiedBy); Assert.Null(line.AnalysisJson); Assert.False(line.Recalculated);
    }
    internal static void Evidence(ProductionPlanLine line)
    {
        Assert.Equal(PlanId, line.PlanId); Assert.Equal(February, line.Month); Assert.Equal(History, line.HistoryMonth); Assert.Equal("SKU001", line.Sku);
        Assert.Equal("Milk", line.ProductName); Assert.Equal("WH-A", line.WarehouseCode); Assert.Equal("Warehouse A", line.WarehouseName);
        Assert.Equal(1, line.OrderCount); Assert.Equal(28m, line.OrderedCartons); Assert.Equal(28, line.SuggestedCartons); Assert.Equal(28, line.PublishedCartons);
        Assert.Null(line.SourceOrdersJson); Assert.Null(line.AnalysisJson); Assert.Equal(2, line.TransitDays); Assert.False(line.Recalculated);
    }
    internal static void Untouched(ProductionPlanLine line)
    { Assert.Equal(28, line.PlannedCartons); Assert.Equal(Enumerable.Repeat(1, 28), line.DailyCartons); Assert.Null(line.PreviousCartons); Evidence(line); }
    internal static void Error(Action act, string code, string message)
    { var error = Assert.Throws<InventoryOperationException>(act); Assert.Equal(code, error.Code); Assert.Equal(message, error.Message); }
    public void Dispose() => CultureInfo.CurrentCulture = previous;
}
