using FSCM.Domain.Allocation;

namespace FSCM.Application.Features.AllocationRuns;

public sealed record ComparisonOrderLine(string OrderCode, string RetailerCode, string Sku, int Quantity);
public sealed record ComparisonWeights(decimal ShelfLife, decimal Distance, decimal Coverage);
public sealed record AllocationComparisonRequest(int? OrderCount, int Seed, int HorizonDays,
    ComparisonWeights? Weights, IReadOnlyList<ComparisonOrderLine>? OrderLines, string? Scenario = null,
    bool IncludeFefo = false);

public sealed record ComparisonMetrics(int FulfilledOrders, decimal FulfillmentPercent, decimal AllocatedQuantity,
    decimal UnfulfilledQuantity, int UntouchedBatches, int DepletedBatches, int PartialBatches, int SharedBatches,
    int MultiWarehouseOrders, int WarehouseLegs, decimal RouteKilometers, decimal AverageLifeHours,
    decimal AtRiskAllocatedQuantity, decimal AtRiskRemainingQuantity, int AtRiskClearedBatches, int AtRiskRemainingBatches,
    decimal TransferredAllocatedQuantity);
public sealed record ComparisonDraw(string Sku, string BatchCode, string WarehouseCode, decimal Quantity,
    decimal LifeHoursAtArrival);
public sealed record ComparisonOrder(string OrderCode, bool Fulfilled, string? ShortageReason, IReadOnlyList<ComparisonDraw> Draws);
public sealed record ComparisonBatch(string BatchCode, decimal RemainingQuantity, int OrdersUsingBatch);
public sealed record ComparisonProfile(string Key, AllocationWeights? Weights, ComparisonMetrics Metrics,
    IReadOnlyList<ComparisonOrder> Orders, IReadOnlyList<ComparisonBatch> Batches);
public sealed record ComparisonStock(string BatchCode, string Sku, string WarehouseCode, DateTimeOffset ReceivedAt,
    DateTimeOffset ExpiresAt, decimal StartingQuantity, bool AtRisk, string? TransferredFrom);
public sealed record AllocationComparisonReport(int Seed, bool Imported, DateTimeOffset AsOf, DateTimeOffset HorizonEnd,
    decimal MaximumDistanceMeters, int OrderCount, decimal RequestedQuantity, decimal AtRiskStartingQuantity,
    IReadOnlyList<ComparisonOrderLine> OrderLines, IReadOnlyList<ComparisonStock> Stock, IReadOnlyList<ComparisonProfile> Profiles,
    string Scenario);

public static class AllocationComparison
{
    public const int MaximumOrders = 500;
    private static readonly string[] Skus = ["SKU-1", "SKU-2", "SKU-3"];
    private static readonly IReadOnlyDictionary<Guid, string> SkusById =
        Skus.Select((sku, index) => (sku, index)).ToDictionary(item => Id(item.index), item => item.sku);
    private static readonly string[] Retailers = ["RT-1", "RT-2", "RT-3"];
    private static readonly int[] ShelfLives = [168, 336, 720];
    private static readonly TimeSpan VietnamOffset = TimeSpan.FromHours(7);
    private static readonly DateTimeOffset AsOf = new(2026, 11, 11, 8, 0, 0, VietnamOffset);
    private static readonly DateTimeOffset TransferAsOf = new(2026, 12, 6, 8, 0, 0, VietnamOffset);
    private const int WarehouseCount = 4;

    public static AllocationComparisonReport Run(AllocationComparisonRequest request, AllocationWeights published,
        CancellationToken cancellationToken = default)
    {
        if (request.HorizonDays is < 1 or > 30)
            throw new ArgumentException("Kỳ theo dõi phải từ 1 đến 30 ngày.");
        if (request.Weights is { } input && (input.ShelfLife < 0 || input.Distance < 0 || input.Coverage < 0 ||
                input.ShelfLife > 1 || input.Distance > 1 || input.Coverage > 1 ||
                input.ShelfLife + input.Distance + input.Coverage != 1))
            throw new ArgumentException("Trọng số phải nằm trong khoảng 0–100% và có tổng bằng 100%.");

        var scenario = request.Scenario ?? "mixed";
        if (scenario is not ("mixed" or "transfer" or "routine" or "shortage"))
            throw new ArgumentException("Kịch bản mô phỏng không hợp lệ.");
        var isTransfer = scenario == "transfer";
        var asOf = isTransfer ? TransferAsOf : AsOf;
        var imported = request.OrderLines is not null;
        if (imported == request.OrderCount.HasValue)
            throw new ArgumentException("Chọn số đơn sinh tự động hoặc gửi danh sách đơn nhập từ Excel.");
        var rows = imported ? ValidateImport(request.OrderLines!) :
            GenerateOrders(request.Seed, request.OrderCount!.Value, isTransfer);
        var orders = rows.GroupBy(line => line.OrderCode, StringComparer.OrdinalIgnoreCase).Select((group, index) =>
        {
            var retailer = Array.IndexOf(Retailers, group.First().RetailerCode);
            return new PlannerOrder(Id(1000 + index), group.Key, Id(100 + retailer), index + 1, LocalDate(asOf),
                group.Select((line, lineIndex) =>
                {
                    var product = Array.IndexOf(Skus, line.Sku);
                    return new PlannerLine(Id(2000 + index * Skus.Length + lineIndex), Id(product), line.Sku,
                        lineIndex + 1, line.Quantity, isTransfer ? 720 : ShelfLives[product], .2m + retailer * .05m);
                }).ToArray());
        }).ToArray();
        var transfers = isTransfer ? TransferStock(orders.Length, rows.Select(row => row.Sku).ToHashSet()) : [];
        IReadOnlyList<PlannerBatch> stock = isTransfer ? transfers.Select(row => row.Batch).ToArray() :
            GenerateStock(request.Seed, orders.Length, scenario);
        var transferredFrom = transfers.Where(row => row.FromWarehouse is not null)
            .ToDictionary(row => row.Batch.BatchId, row => row.FromWarehouse);
        var routes = (from warehouse in Enumerable.Range(0, WarehouseCount)
                      from retailer in Enumerable.Range(0, Retailers.Length)
                      select ((Id(10 + warehouse), Id(100 + retailer)), Route(warehouse, retailer, asOf)))
            .ToDictionary(pair => pair.Item1, pair => pair.Item2);
        var horizon = asOf.AddDays(request.HorizonDays);
        var atRisk = stock.Where(batch => batch.ExpiresAt <= horizon).Select(batch => batch.BatchId).ToHashSet();
        var requested = rows.Sum(row => (decimal)row.Quantity);

        var profiles = new List<ComparisonProfile>
        {
            Replay("current", published),
            Replay("fifo", published, AllocationBatchOrder.Fifo)
        };
        if (request.IncludeFefo)
        {
            profiles.Add(Replay("fefo", published, AllocationBatchOrder.Fefo));
            profiles.Add(Replay("nearestFefo", published, AllocationBatchOrder.NearestWarehouseFefo));
        }
        if (request.Weights is { } weights)
            profiles.Add(Replay("trial", published with
            {
                ShelfLife = weights.ShelfLife, Distance = weights.Distance, Coverage = weights.Coverage
            }));

        return new(request.Seed, imported, asOf, horizon, published.MaximumDistanceMeters, orders.Length, requested,
            stock.Where(batch => atRisk.Contains(batch.BatchId)).Sum(batch => batch.RemainingQuantity), rows,
            stock.Select(batch => new ComparisonStock(batch.BatchCode, SkusById[batch.ProductId],
                batch.WarehouseCode, batch.ReceivedAt!.Value, batch.ExpiresAt, batch.RemainingQuantity,
                atRisk.Contains(batch.BatchId), transferredFrom.GetValueOrDefault(batch.BatchId))).ToArray(), profiles, scenario);

        ComparisonProfile Replay(string key, AllocationWeights weights, AllocationBatchOrder batchOrder = AllocationBatchOrder.Weighted)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var plan = new AllocationPlanner(new AllocationEngine(weights)).Plan(orders, stock,
                (warehouse, retailer) => routes[(warehouse, retailer)], batchOrder);
            var stockById = stock.ToDictionary(batch => batch.BatchId);
            var batchUses = new Dictionary<Guid, int>();
            var orderResults = new List<ComparisonOrder>();
            var warehouseLegs = 0;
            var multiWarehouse = 0;
            decimal routeMeters = 0, quantity = 0, lifeHours = 0, atRiskAllocated = 0, transferredAllocated = 0;
            var ordersById = orders.ToDictionary(order => order.RunOrderId);
            foreach (var order in plan.Orders)
            {
                var inputOrder = ordersById[order.RunOrderId];
                var warehouses = order.Allocations.Select(draw => draw.WarehouseId).Distinct().ToArray();
                warehouseLegs += warehouses.Length;
                if (warehouses.Length > 1) multiWarehouse++;
                routeMeters += warehouses.Sum(warehouse => routes[(warehouse, inputOrder.RetailerId)].DistanceMeters);
                foreach (var batchId in order.Allocations.Select(draw => draw.BatchId).Distinct())
                    batchUses[batchId] = batchUses.GetValueOrDefault(batchId) + 1;

                var skusByLine = inputOrder.Lines.ToDictionary(line => line.RunLineId, line => line.Sku);
                var draws = new List<ComparisonDraw>();
                foreach (var draw in order.Allocations)
                {
                    var batch = stockById[draw.BatchId];
                    quantity += draw.Quantity;
                    lifeHours += draw.Quantity * draw.RemainingShelfLifeHours;
                    if (atRisk.Contains(draw.BatchId)) atRiskAllocated += draw.Quantity;
                    if (transferredFrom.ContainsKey(draw.BatchId)) transferredAllocated += draw.Quantity;
                    draws.Add(new(skusByLine[draw.RunLineId], batch.BatchCode, batch.WarehouseCode,
                        draw.Quantity, draw.RemainingShelfLifeHours));
                }
                orderResults.Add(new(order.OrderCode, order.IsFullyAllocated, order.ShortageReason, draws));
            }

            var fulfilled = orderResults.Count(order => order.Fulfilled);
            var depleted = plan.RemainingPool.Count(pair => pair.Value == 0);
            var untouched = stock.Count(batch => !batchUses.ContainsKey(batch.BatchId));
            var riskLeft = atRisk.Count(id => plan.RemainingPool[id] > 0);
            var metrics = new ComparisonMetrics(fulfilled, fulfilled * 100m / orders.Length, quantity, requested - quantity,
                untouched, depleted, stock.Count - untouched - depleted, batchUses.Count(pair => pair.Value > 1),
                multiWarehouse, warehouseLegs, routeMeters / 1000, quantity == 0 ? 0 : lifeHours / quantity,
                atRiskAllocated, atRisk.Sum(id => plan.RemainingPool[id]), atRisk.Count - riskLeft, riskLeft, transferredAllocated);
            return new(key, batchOrder == AllocationBatchOrder.Weighted ? weights : null, metrics, orderResults, stock.Select(batch =>
                new ComparisonBatch(batch.BatchCode, plan.RemainingPool[batch.BatchId],
                    batchUses.GetValueOrDefault(batch.BatchId))).ToArray());
        }
    }

    private static ComparisonOrderLine[] ValidateImport(IReadOnlyList<ComparisonOrderLine> rows)
    {
        if (rows.Count is < 1 or > MaximumOrders * 3)
            throw new ArgumentException("Tệp phải có từ 1 đến 1.500 dòng đơn hàng.");
        var normalized = rows.Select((line, index) =>
        {
            var order = line?.OrderCode?.Trim();
            var retailer = line?.RetailerCode?.Trim().ToUpperInvariant();
            var sku = line?.Sku?.Trim().ToUpperInvariant();
            if (order is null || order.Length is < 1 or > 60 || !Retailers.Contains(retailer) ||
                !Skus.Contains(sku) || line is null || line.Quantity is < 1 or > 100000)
                throw new ArgumentException($"Dòng dữ liệu {index + 1} cần mã đơn (1–60 ký tự), mã RT-1 đến RT-3, mã SKU-1 đến SKU-3 và số thùng nguyên từ 1 đến 100.000.");
            return new ComparisonOrderLine(order, retailer!, sku!, line.Quantity);
        }).ToArray();
        var groups = normalized.GroupBy(line => line.OrderCode, StringComparer.OrdinalIgnoreCase).ToArray();
        if (groups.Length > MaximumOrders) throw new ArgumentException("Chỉ hỗ trợ tối đa 500 đơn hàng mỗi lần.");
        foreach (var group in groups)
        {
            if (group.Select(line => line.RetailerCode).Distinct().Count() != 1)
                throw new ArgumentException($"Đơn {group.Key} có nhiều mã nhà bán lẻ.");
            if (group.Select(line => line.Sku).Distinct().Count() != group.Count())
                throw new ArgumentException($"Đơn {group.Key} có SKU bị lặp.");
        }
        return normalized;
    }

    private static ComparisonOrderLine[] GenerateOrders(int seed, int count, bool transfer)
    {
        if (count is < 1 or > MaximumOrders)
            throw new ArgumentException("Số đơn mô phỏng phải từ 1 đến 500.");
        var random = new Random(seed);
        var rows = new List<ComparisonOrderLine>();
        for (var order = 0; order < count; order++)
        {
            if (transfer)
            {
                rows.Add(new($"TEST-{order + 1:D4}", Retailers[0], Skus[2], order == 0 ? 24 : random.Next(6, 31)));
                continue;
            }
            var retailer = Retailers[random.Next(Retailers.Length)];
            foreach (var sku in Skus.OrderBy(_ => random.Next()).Take(random.Next(1, Skus.Length + 1)))
                rows.Add(new($"TEST-{order + 1:D4}", retailer, sku, random.Next(6, 31)));
        }
        return rows.ToArray();
    }

    private static (PlannerBatch Batch, string? FromWarehouse)[] TransferStock(int orderCount, IReadOnlySet<string> orderedSkus)
    {
        // Both batches are at WH-1 before any order is replayed. The transfer keeps its expiry.
        var freshExpiry = new DateTimeOffset(2026, 12, 30, 23, 59, 0, VietnamOffset);
        var transferExpiry = new DateTimeOffset(2026, 12, 15, 23, 59, 0, VietnamOffset);
        var quantity = orderCount * 24;
        return Skus.SelectMany((sku, product) => !orderedSkus.Contains(sku) ? [] :
            new (PlannerBatch Batch, string? FromWarehouse)[]
        {
            (new(Id(600 + product * 2), $"{sku}-NHAP-MOI", Id(10), "WH-1", Id(product), freshExpiry, quantity)
                { ReceivedAt = TransferAsOf.AddDays(-1) }, null),
            (new(Id(601 + product * 2), $"{sku}-LUAN-CHUYEN", Id(10), "WH-1", Id(product), transferExpiry, quantity)
                { ReceivedAt = TransferAsOf.AddHours(-2) }, "WH-4")
        }).ToArray();
    }

    private static IReadOnlyList<PlannerBatch> GenerateStock(int seed, int orderCount, string scenario)
    {
        var random = new Random(seed ^ 0x357BC9);
        var stock = new List<PlannerBatch>();
        double[] lifeFractions = scenario == "routine" ? [.44, .58, .72, .86] : [.16, .30, .50, .80];
        for (var product = 0; product < Skus.Length; product++)
        for (var warehouse = 0; warehouse < WarehouseCount; warehouse++)
        for (var batch = 0; batch < lifeFractions.Length; batch++)
        {
            var warehouseCode = $"WH-{warehouse + 1}";
            var expiryIndex = scenario == "routine" ? batch : (batch + warehouse) % lifeFractions.Length;
            var life = ShelfLives[product] * lifeFractions[expiryIndex];
            var scale = scenario == "shortage" ? (warehouse == 3 ? 55 : 12) : 100;
            var quantity = Math.Max(scenario == "shortage" ? 1 : 6, orderCount * random.Next(48, 96) * scale / 10000);
            var jitter = random.Next(-4, 5);
            var expiryOffset = scenario == "routine" ? -warehouse : jitter;
            stock.Add(new(Id(500 + stock.Count), $"{Skus[product]}-{warehouseCode}-B{batch + 1}",
                Id(10 + warehouse), warehouseCode, Id(product), AsOf.AddHours(life + expiryOffset), quantity)
            {
                ReceivedAt = AsOf.AddHours(-24 * (lifeFractions.Length - batch) - warehouse)
            });
        }
        return stock;
    }

    private static PlannerRoute Route(int warehouse, int retailer, DateTimeOffset asOf)
    {
        var distance = 2000 + ((warehouse + retailer) % 4) * 4500;
        var arrival = asOf.AddHours(2 + distance / 5000d);
        return new(distance, arrival, LocalDate(arrival));
    }

    private static DateOnly LocalDate(DateTimeOffset time) => DateOnly.FromDateTime(time.ToOffset(VietnamOffset).DateTime);
    private static Guid Id(int value) => new(value + 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1);
}
