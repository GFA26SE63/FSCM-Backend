using System.Text.Json;
using FSCM.Application.Features.ProductionPlanning;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.ProductionPlanning;

public sealed class DemandForecastV2Tests
{
    private static readonly DateOnly Cutoff = new(2026, 11, 30);
    private static readonly DateOnly Target = new(2027, 1, 1);
    private static readonly DateOnly LastClosed = new(2026, 11, 1);
    private static readonly HashSet<string> ErpMethods = ["average12", "seasonal", "trend", "sparse"];

    private static ProductionDemand Row(DateOnly month, decimal amount) =>
        new(month, Guid.Empty, "SKU025", "Sản phẩm", Guid.Empty, "WH-Q7", "Quận 7", 1, amount);

    private static ProductionDemand[] Months(params decimal[] amounts) =>
        amounts.Select((x, i) => Row(LastClosed.AddMonths(1 + i - amounts.Length), x)).ToArray();

    private static ForecastResult Predict(params ProductionDemand[] rows) =>
        DemandForecastV2.Predict(Target, Cutoff, rows);

    private static ForecastCandidate Option(ForecastResult result, string method) =>
        Assert.Single(result.Candidates, x => x.Method == method);
}
