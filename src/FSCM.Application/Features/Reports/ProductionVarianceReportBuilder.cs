namespace FSCM.Application.Features.Reports;

public sealed record ScheduledVarianceSlice(
    DateOnly Date,
    Guid ProductId,
    string Sku,
    string ProductName,
    Guid WarehouseId,
    string WarehouseCode,
    string WarehouseName,
    string ProductionLine,
    string? ProductionLineName,
    int Cartons);

public sealed record WarehouseLookupRow(Guid Id, string Code, string Name);

public static class ProductionVarianceReportBuilder
{
    public const string UnassignedLineCode = "UNASSIGNED";
    public const string UnassignedLineLabel = "Chưa xếp line / V1";
    public const int MaxPeriodDays = 366;

    public static void Validate(ProductionVarianceReportQuery query)
    {
        if (query.FromDate == default || query.ToDate == default || query.ToDate < query.FromDate ||
            query.ToDate == DateOnly.MaxValue || query.ToDate.DayNumber - query.FromDate.DayNumber >= MaxPeriodDays)
            throw ReportOperationException.Validation("Chọn khoảng ngày hợp lệ, tối đa 366 ngày.");

        _ = NormalizeLine(query.ProductionLine);
        _ = NormalizeStatus(query.Status);
    }

    public static string? NormalizeLine(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var code = value.Trim().ToUpperInvariant();
        if (code == UnassignedLineCode || (code.Length == 1 && code[0] is >= 'A' and <= 'Z'))
            return code;
        throw ReportOperationException.Validation("Mã dây chuyền phải là một chữ cái A–Z hoặc UNASSIGNED.");
    }

    public static string? NormalizeStatus(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var status = value.Trim().ToLowerInvariant();
        return status is ProductionVarianceStatus.Short or ProductionVarianceStatus.OnTarget or
            ProductionVarianceStatus.Over or ProductionVarianceStatus.Unscheduled or
            ProductionVarianceStatus.Unavailable
            ? status
            : throw ReportOperationException.Validation("Trạng thái đối chiếu không hợp lệ.");
    }

    public static ProductionVarianceReportResult Build(
        ProductionVarianceReportQuery query,
        IReadOnlyCollection<ScheduledVarianceSlice> scheduled,
        FactoryProductionActualsReport? actuals,
        bool factoryAvailable,
        IReadOnlyDictionary<Guid, WarehouseLookupRow> warehouses,
        IReadOnlyList<string> notes)
    {
        Validate(query);
        var lineFilter = NormalizeLine(query.ProductionLine);
        var statusFilter = NormalizeStatus(query.Status);
        var search = string.IsNullOrWhiteSpace(query.Search) ? null : query.Search.Trim();

        var lineCatalog = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var item in scheduled)
            lineCatalog.TryAdd(item.ProductionLine, LineLabel(item.ProductionLine, item.ProductionLineName));
        if (factoryAvailable && actuals is not null)
        {
            foreach (var item in actuals.Lines)
            {
                var label = LineLabel(item.ProductionLine, item.ProductionLineName);
                if (!string.IsNullOrWhiteSpace(item.ProductionLineName) || !lineCatalog.ContainsKey(item.ProductionLine))
                    lineCatalog[item.ProductionLine] = label;
            }
        }
        var availableLines = lineCatalog
            .OrderBy(x => x.Key == UnassignedLineCode ? 1 : 0)
            .ThenBy(x => x.Key, StringComparer.Ordinal)
            .Select(x => new ProductionVarianceLineOption(x.Key, x.Value))
            .ToArray();

        static bool MatchesText(string? code, string? name, string? term) =>
            term is null ||
            (code is not null && code.Contains(term, StringComparison.OrdinalIgnoreCase)) ||
            (name is not null && name.Contains(term, StringComparison.OrdinalIgnoreCase));

        var scopedScheduled = scheduled.Where(x =>
            (!query.ProductId.HasValue || x.ProductId == query.ProductId.Value) &&
            (lineFilter is null || string.Equals(x.ProductionLine, lineFilter, StringComparison.OrdinalIgnoreCase)) &&
            MatchesText(x.Sku, x.ProductName, search)).ToArray();

        var actualLines = factoryAvailable && actuals is not null
            ? actuals.Lines.Where(x =>
                (!query.ProductId.HasValue || x.ProductId == query.ProductId.Value) &&
                (lineFilter is null || string.Equals(x.ProductionLine, lineFilter, StringComparison.OrdinalIgnoreCase)) &&
                MatchesText(x.Sku, x.ProductName, search)).ToArray()
            : [];

        var actualWarehouses = factoryAvailable && actuals is not null
            ? actuals.Warehouses.Where(x =>
                (!query.ProductId.HasValue || x.ProductId == query.ProductId.Value) &&
                (lineFilter is null || string.Equals(x.ProductionLine, lineFilter, StringComparison.OrdinalIgnoreCase))).ToArray()
            : [];

        var summaryWarehouses = actualWarehouses.Where(x => MatchesText(x.Sku, x.ProductName, search)).ToArray();

        var receivedByDateLineProduct = summaryWarehouses
            .GroupBy(x => (x.ProductionDate, x.ProductionLine, x.ProductId))
            .ToDictionary(g => g.Key, g => g.Sum(r => r.ReceivedScheduledCartons + r.ReceivedSupplementalCartons));

        var skuBuckets = new Dictionary<Guid, MetricBucket>();
        var dateBuckets = new Dictionary<(DateOnly Date, Guid ProductId), MetricBucket>();
        var lineSummaryBuckets = new Dictionary<string, MetricBucket>(StringComparer.Ordinal);
        var lineBuckets = new Dictionary<(string Line, Guid ProductId), MetricBucket>();

        static MetricBucket GetOrCreate<TKey>(Dictionary<TKey, MetricBucket> map, TKey key, string sku, string productName) where TKey : notnull
        {
            if (!map.TryGetValue(key, out var bucket))
            {
                bucket = new(sku, productName);
                map.Add(key, bucket);
            }
            else if (string.IsNullOrEmpty(bucket.Sku) && !string.IsNullOrEmpty(sku))
            {
                bucket.Sku = sku;
                bucket.ProductName = productName;
            }
            return bucket;
        }

        foreach (var row in scopedScheduled)
        {
            GetOrCreate(skuBuckets, row.ProductId, row.Sku, row.ProductName).AddScheduled(row.Cartons);
            GetOrCreate(dateBuckets, (row.Date, row.ProductId), row.Sku, row.ProductName).AddScheduled(row.Cartons);
            GetOrCreate(lineSummaryBuckets, row.ProductionLine, row.ProductionLine, LineLabel(row.ProductionLine, lineCatalog.GetValueOrDefault(row.ProductionLine)))
                .AddScheduled(row.Cartons);
            GetOrCreate(lineBuckets, (row.ProductionLine, row.ProductId), row.Sku, row.ProductName).AddScheduled(row.Cartons);
        }

        foreach (var row in actualLines)
        {
            var dispatched = row.DispatchedCartons + row.ReceivedCartons;
            var physicalReceived = receivedByDateLineProduct.GetValueOrDefault((row.ProductionDate, row.ProductionLine, row.ProductId));
            GetOrCreate(skuBuckets, row.ProductId, row.Sku, row.ProductName)
                .AddActual(row.ScheduledCartons, row.SupplementalCartons, row.PackedCartons, dispatched, physicalReceived);
            GetOrCreate(dateBuckets, (row.ProductionDate, row.ProductId), row.Sku, row.ProductName)
                .AddActual(row.ScheduledCartons, row.SupplementalCartons, row.PackedCartons, dispatched, physicalReceived);
            GetOrCreate(lineSummaryBuckets, row.ProductionLine, row.ProductionLine, LineLabel(row.ProductionLine, lineCatalog.GetValueOrDefault(row.ProductionLine)))
                .AddActual(row.ScheduledCartons, row.SupplementalCartons, row.PackedCartons, dispatched, physicalReceived);
            GetOrCreate(lineBuckets, (row.ProductionLine, row.ProductId), row.Sku, row.ProductName)
                .AddActual(row.ScheduledCartons, row.SupplementalCartons, row.PackedCartons, dispatched, physicalReceived);
        }

        var allSkuRows = skuBuckets
            .Select(kvp =>
            {
                var m = kvp.Value.Snapshot(factoryAvailable);
                return new ProductionVarianceSkuRow(
                    kvp.Key, kvp.Value.Sku, kvp.Value.ProductName, m.Scheduled, m.ActualScheduled,
                    m.ActualSupplemental, m.ActualTotal, m.Variance, m.Pct,
                    m.Dispatched, m.Received, m.Packed, m.Status);
            })
            .OrderBy(x => x.Sku, StringComparer.Ordinal)
            .ThenBy(x => x.ProductId)
            .ToArray();

        var totalScheduled = scopedScheduled.Sum(x => (long)x.Cartons);
        ProductionVarianceSummary summary;
        if (!factoryAvailable)
        {
            summary = new(totalScheduled, null, null, null, null, null, null, null, null, null, null, null, null);
        }
        else
        {
            var actualSched = actualLines.Sum(x => x.ScheduledCartons);
            var actualSupp = actualLines.Sum(x => x.SupplementalCartons);
            var actualTotal = actualSched + actualSupp;
            var packed = actualLines.Sum(x => x.PackedCartons);
            var whDispatched = summaryWarehouses.Sum(x => x.DispatchedScheduledCartons + x.DispatchedSupplementalCartons);
            var whReceived = summaryWarehouses.Sum(x => x.ReceivedScheduledCartons + x.ReceivedSupplementalCartons);
            summary = new(
                totalScheduled,
                actualSched,
                actualSupp,
                actualTotal,
                actualSched - totalScheduled,
                Percent(actualSched, totalScheduled),
                whDispatched,
                whReceived,
                packed,
                allSkuRows.Count(x => x.Status == ProductionVarianceStatus.Short),
                allSkuRows.Count(x => x.Status == ProductionVarianceStatus.OnTarget),
                allSkuRows.Count(x => x.Status == ProductionVarianceStatus.Over),
                allSkuRows.Count(x => x.Status == ProductionVarianceStatus.Unscheduled));
        }

        var bySku = allSkuRows.Where(x => statusFilter is null || x.Status == statusFilter).ToArray();

        var byDate = dateBuckets
            .Select(kvp =>
            {
                var m = kvp.Value.Snapshot(factoryAvailable);
                return new ProductionVarianceDateRow(
                    kvp.Key.Date, kvp.Key.ProductId, kvp.Value.Sku, kvp.Value.ProductName, m.Scheduled,
                    m.ActualScheduled, m.ActualSupplemental, m.ActualTotal, m.Variance, m.Pct,
                    m.Dispatched, m.Received, m.Packed, m.Status);
            })
            .Where(x => statusFilter is null || x.Status == statusFilter)
            .OrderByDescending(x => x.Date)
            .ThenBy(x => x.Sku, StringComparer.Ordinal)
            .ToArray();

        var lineSummaries = lineSummaryBuckets
            .Select(kvp =>
            {
                var m = kvp.Value.Snapshot(factoryAvailable);
                return new ProductionVarianceLineSummary(
                    kvp.Key, LineLabel(kvp.Key, lineCatalog.GetValueOrDefault(kvp.Key)),
                    m.Scheduled, m.ActualScheduled, m.ActualSupplemental, m.ActualTotal,
                    m.Variance, m.Pct, m.Packed, m.Dispatched, m.Received, m.Status);
            })
            .OrderBy(x => x.ProductionLine == UnassignedLineCode ? 1 : 0)
            .ThenBy(x => x.ProductionLine, StringComparer.Ordinal)
            .ToArray();

        var byLine = lineBuckets
            .Select(kvp =>
            {
                var m = kvp.Value.Snapshot(factoryAvailable);
                return new ProductionVarianceLineRow(
                    kvp.Key.Line, LineLabel(kvp.Key.Line, lineCatalog.GetValueOrDefault(kvp.Key.Line)),
                    kvp.Key.ProductId, kvp.Value.Sku, kvp.Value.ProductName, m.Scheduled,
                    m.ActualScheduled, m.ActualSupplemental, m.ActualTotal, m.Variance, m.Pct,
                    m.Packed, m.Dispatched, m.Received, m.Status);
            })
            .Where(x => statusFilter is null || x.Status == statusFilter)
            .OrderBy(x => x.ProductionLine == UnassignedLineCode ? 1 : 0)
            .ThenBy(x => x.ProductionLine, StringComparer.Ordinal)
            .ThenBy(x => x.Sku, StringComparer.Ordinal)
            .ToArray();

        // Tab 4: warehouse progress scoped to (warehouseId, search including warehouse code/name, productId, productionLine).
        var whScheduled = scheduled.Where(x =>
            (!query.ProductId.HasValue || x.ProductId == query.ProductId.Value) &&
            (lineFilter is null || string.Equals(x.ProductionLine, lineFilter, StringComparison.OrdinalIgnoreCase)) &&
            (!query.WarehouseId.HasValue || x.WarehouseId == query.WarehouseId.Value) &&
            (MatchesText(x.Sku, x.ProductName, search) || MatchesText(x.WarehouseCode, x.WarehouseName, search)));

        var whActuals = actualWarehouses.Where(x =>
        {
            if (query.WarehouseId.HasValue && x.DestinationWarehouseId != query.WarehouseId.Value) return false;
            var wh = warehouses.GetValueOrDefault(x.DestinationWarehouseId);
            return MatchesText(x.Sku, x.ProductName, search) || MatchesText(wh?.Code, wh?.Name, search);
        });

        var whBuckets = new Dictionary<(Guid WarehouseId, Guid ProductId), WarehouseBucket>();
        foreach (var row in whScheduled)
        {
            if (!whBuckets.TryGetValue((row.WarehouseId, row.ProductId), out var bucket))
            {
                bucket = new(row.WarehouseCode, row.WarehouseName, row.Sku, row.ProductName);
                whBuckets.Add((row.WarehouseId, row.ProductId), bucket);
            }
            bucket.Scheduled += row.Cartons;
        }
        foreach (var row in whActuals)
        {
            if (!whBuckets.TryGetValue((row.DestinationWarehouseId, row.ProductId), out var bucket))
            {
                var info = warehouses.GetValueOrDefault(row.DestinationWarehouseId);
                bucket = new(info?.Code ?? row.DestinationWarehouseId.ToString("N")[..8], info?.Name ?? "Kho không xác định",
                    row.Sku, row.ProductName);
                whBuckets.Add((row.DestinationWarehouseId, row.ProductId), bucket);
            }
            bucket.DispatchedScheduled += row.DispatchedScheduledCartons;
            bucket.DispatchedSupplemental += row.DispatchedSupplementalCartons;
            bucket.ReceivedScheduled += row.ReceivedScheduledCartons;
            bucket.ReceivedSupplemental += row.ReceivedSupplementalCartons;
        }

        var byWarehouse = whBuckets
            .Select(kvp =>
            {
                var b = kvp.Value;
                if (!factoryAvailable)
                {
                    return new ProductionVarianceWarehouseRow(
                        kvp.Key.WarehouseId, b.WarehouseCode, b.WarehouseName, kvp.Key.ProductId, b.Sku, b.ProductName,
                        b.Scheduled, null, null, null, null, null, null, null, null, null,
                        ProductionVarianceStatus.Unavailable);
                }
                var dispatchedTotal = b.DispatchedScheduled + b.DispatchedSupplemental;
                var receivedTotal = b.ReceivedScheduled + b.ReceivedSupplemental;
                var variance = b.ReceivedScheduled - b.Scheduled;
                var pct = Percent(b.ReceivedScheduled, b.Scheduled);
                var status = b.Scheduled == 0 && (receivedTotal > 0 || dispatchedTotal > 0)
                    ? ProductionVarianceStatus.Unscheduled
                    : Classify(b.Scheduled, variance, receivedTotal);
                return new ProductionVarianceWarehouseRow(
                    kvp.Key.WarehouseId, b.WarehouseCode, b.WarehouseName, kvp.Key.ProductId, b.Sku, b.ProductName,
                    b.Scheduled, b.DispatchedScheduled, b.DispatchedSupplemental, dispatchedTotal,
                    b.ReceivedScheduled, b.ReceivedSupplemental, receivedTotal,
                    dispatchedTotal - receivedTotal, variance, pct, status);
            })
            .Where(x => statusFilter is null || x.Status == statusFilter)
            .OrderBy(x => x.WarehouseCode, StringComparer.Ordinal)
            .ThenBy(x => x.Sku, StringComparer.Ordinal)
            .ToArray();

        return new(
            query.FromDate,
            query.ToDate,
            factoryAvailable,
            summary,
            bySku,
            byDate,
            lineSummaries,
            byLine,
            byWarehouse,
            availableLines,
            notes.ToArray());
    }

    private static string LineLabel(string code, string? name) =>
        !string.IsNullOrWhiteSpace(name) ? name :
        code == UnassignedLineCode ? UnassignedLineLabel : $"Dây chuyền {code}";

    private static decimal? Percent(long actual, long scheduled) =>
        scheduled <= 0 ? null : decimal.Round(actual * 100m / scheduled, 2, MidpointRounding.AwayFromZero);

    private static string Classify(long scheduled, long variance, long actualTotal)
    {
        if (scheduled == 0 && actualTotal > 0) return ProductionVarianceStatus.Unscheduled;
        if (variance < 0) return ProductionVarianceStatus.Short;
        return variance == 0 ? ProductionVarianceStatus.OnTarget : ProductionVarianceStatus.Over;
    }

    private sealed class MetricBucket(string sku, string productName)
    {
        public string Sku = sku;
        public string ProductName = productName;
        public long Scheduled;
        public long ActualScheduled;
        public long ActualSupplemental;
        public long Packed;
        public long Dispatched;
        public long Received;

        public void AddScheduled(long cartons) => Scheduled += cartons;

        public void AddActual(long scheduled, long supplemental, long packed, long dispatched, long received)
        {
            ActualScheduled += scheduled;
            ActualSupplemental += supplemental;
            Packed += packed;
            Dispatched += dispatched;
            Received += received;
        }

        public (long Scheduled, long? ActualScheduled, long? ActualSupplemental, long? ActualTotal,
            long? Variance, decimal? Pct, long? Packed, long? Dispatched, long? Received, string Status) Snapshot(bool available)
        {
            if (!available)
                return (Scheduled, null, null, null, null, null, null, null, null, ProductionVarianceStatus.Unavailable);
            var actualTotal = ActualScheduled + ActualSupplemental;
            var variance = ActualScheduled - Scheduled;
            return (Scheduled, ActualScheduled, ActualSupplemental, actualTotal, variance,
                Percent(ActualScheduled, Scheduled), Packed, Dispatched, Received,
                Classify(Scheduled, variance, actualTotal));
        }
    }

    private sealed class WarehouseBucket(string warehouseCode, string warehouseName, string sku, string productName)
    {
        public readonly string WarehouseCode = warehouseCode;
        public readonly string WarehouseName = warehouseName;
        public readonly string Sku = sku;
        public readonly string ProductName = productName;
        public long Scheduled;
        public long DispatchedScheduled;
        public long DispatchedSupplemental;
        public long ReceivedScheduled;
        public long ReceivedSupplemental;
    }
}
