using System.Globalization;
using System.Text;
using FSCM.Application.Features.ProductionPlanning;
using Microsoft.VisualBasic.FileIO;

// Replay monthly demand only. Production quantities after stock, safety or scheduling
// are deliberately not scored against customer demand.
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
Console.OutputEncoding = Encoding.UTF8;
if (args.Length != 3 || !Month(args[1], out var first) || !Month(args[2], out var last) || first > last)
{
    Console.Error.WriteLine("Usage: dotnet run --project tools/ProductionForecastBenchmark -- <CSV> <first yyyy-MM> <last yyyy-MM>");
    return 2;
}

try
{
    var data = Read(args[0]);
    if (data.Length == 0 || data.Min(r => r.Month) > first.AddMonths(-2) || data.Max(r => r.Month) < last)
        throw new InvalidDataException("Supply history through the last evaluated month and before the first forecast cutoff.");

    var pairs = data.GroupBy(r => (r.Sku, r.WarehouseCode)).Select(g => g.ToArray()).ToArray();
    var totals = new Score();
    Console.WriteLine("Month\tCutoff\tActual\tV1\tV2\tMonth WAPE V1/V2\tSKU WAPE V1/V2\tSKU-warehouse WAPE V1/V2");
    for (var target = first; target <= last; target = target.AddMonths(1))
    {
        // A plan for T runs in T-1. Only completed months ending with T-2 are visible.
        var lastClosed = target.AddMonths(-2);
        var cutoff = target.AddMonths(-1).AddDays(-1);
        var start = lastClosed.AddMonths(-23);
        var month = new Score();
        var bySku = new Dictionary<string, Volume>();
        foreach (var pair in pairs)
        {
            var history = pair.Where(r => r.Month >= start && r.Month <= lastClosed).ToArray();
            var actual = pair.Where(r => r.Month == target).Sum(r => r.OrderedCartons);
            if (history.Length == 0 && actual == 0) continue;
            var v1 = history.Where(r => r.Month == lastClosed).Sum(r => r.OrderedCartons);
            var v2 = DemandForecastV2.Predict(target, cutoff, history).Forecast;
            var volume = new Volume(actual, v1, v2);
            var sku = pair[0].Sku;
            bySku[sku] = bySku.GetValueOrDefault(sku) + volume;
            month.PairErrors += volume.Errors;
        }
        foreach (var volume in bySku.Values)
        {
            month.SkuErrors += volume.Errors;
            month.Volume += volume;
        }
        month.MonthErrors = month.Volume.Errors;
        totals.Add(month);
        Console.WriteLine($"{target:yyyy-MM}\t{cutoff:yyyy-MM-dd}\t{month}");
    }
    Console.WriteLine($"Total\t-\t{totals}");
    return 0;
}
catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or MalformedLineException)
{
    // A parser exception can contain raw order information. Keep rows out of the console.
    Console.Error.WriteLine(e is InvalidDataException ? e.Message : $"CSV read failed ({e.GetType().Name}).");
    return 1;
}

static bool Month(string text, out DateOnly date) =>
    DateOnly.TryParseExact(text + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture,
        DateTimeStyles.None, out date) && date.Year is >= 3 and <= 9998;

static ProductionDemand[] Read(string path)
{
    using var parser = new TextFieldParser(path, Encoding.UTF8, detectEncoding: true)
    {
        Delimiters = [","], HasFieldsEnclosedInQuotes = true, TrimWhiteSpace = true
    };
    var headers = parser.ReadFields() ?? throw new InvalidDataException("Empty CSV.");
    int Column(string name)
    {
        if (headers.Count(h => h == name) != 1)
            throw new InvalidDataException($"Expected exactly one column named '{name}'.");
        return Array.IndexOf(headers, name);
    }
    var date = Column("Ngày đặt (giờ Việt Nam)");
    var sku = Column("SKU");
    var warehouse = Column("Mã kho");
    var cartons = Column("Số thùng");
    var demand = new Dictionary<(DateOnly Month, string Sku, string Warehouse), decimal>();
    while (!parser.EndOfData)
    {
        var line = parser.LineNumber;
        var fields = parser.ReadFields();
        if (fields?.Length != headers.Length || fields[sku].Length == 0 || fields[warehouse].Length == 0 ||
            !DateTime.TryParseExact(fields[date], ["dd/MM/yyyy HH:mm", "dd/MM/yyyy HH:mm:ss", "dd/MM/yyyy"],
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var when) ||
            !decimal.TryParse(fields[cartons].Replace(',', '.'), NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out var quantity))
            throw new InvalidDataException($"Invalid date, key, column count or carton quantity at CSV line {line}.");
        var key = (new DateOnly(when.Year, when.Month, 1), fields[sku], fields[warehouse]);
        demand[key] = demand.GetValueOrDefault(key) + quantity;
    }

    // Predict takes one SKU/warehouse at a time and reads only month and allocated cartons.
    return demand.Select(r => new ProductionDemand(r.Key.Month, Guid.Empty, r.Key.Sku, "",
        Guid.Empty, r.Key.Warehouse, "", 0, r.Value)).ToArray();
}

readonly record struct Volume(decimal Actual, decimal V1, decimal V2)
{
    public static Volume operator +(Volume a, Volume b) => new(a.Actual + b.Actual, a.V1 + b.V1, a.V2 + b.V2);
    public ErrorPair Errors => new(Math.Abs(Actual - V1), Math.Abs(Actual - V2));
}

readonly record struct ErrorPair(decimal V1, decimal V2)
{
    public static ErrorPair operator +(ErrorPair a, ErrorPair b) => new(a.V1 + b.V1, a.V2 + b.V2);

    public string Wape(decimal actual) => actual == 0 ? "n/a" : $"{V1 / actual:P2} / {V2 / actual:P2}";
}

sealed class Score
{
    public Volume Volume;
    public ErrorPair MonthErrors, SkuErrors, PairErrors;

    public void Add(Score other)
    {
        Volume += other.Volume;
        MonthErrors += other.MonthErrors;
        SkuErrors += other.SkuErrors;
        PairErrors += other.PairErrors;
    }

    public override string ToString() =>
        $"{Volume.Actual:0.######}\t{Volume.V1:0.######}\t{Volume.V2:0.######}\t" +
        $"{MonthErrors.Wape(Volume.Actual)}\t{SkuErrors.Wape(Volume.Actual)}\t{PairErrors.Wape(Volume.Actual)}";
}
