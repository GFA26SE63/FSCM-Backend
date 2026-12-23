using FSCM.Application.Features.Inventory;

namespace FSCM.Application.Features.ProductionPlanning;

public sealed record ProductionSupplyLot(Guid ProductId, Guid WarehouseId, decimal Cartons,
    DateOnly ExpirationDate, DateOnly? DispatchedOn = null, DateOnly? ReadyOn = null);

public sealed record ProductionShelfLife(int? ShelfLifeDays, int MinimumRemainingDays);
public sealed record ProductionSupplySnapshot(DateOnly Today, ProductionSupplyLot[] Lots,
    IReadOnlyDictionary<Guid, ProductionShelfLife> ShelfLife, string[] Warnings);

public sealed record ProductionSupplyRequest(DateOnly Month, Guid ProductId, Guid WarehouseId,
    decimal Forecast, int SafetyDays, int TransitDays, decimal? PriorMonthlyDemand = null,
    int? FixedProduction = null, DateOnly? StartDate = null, DateOnly? EndDate = null,
    int? EffectiveProduction = null);

public sealed record ProductionSupplyBreakdown(int SuggestedCartons, decimal Forecast, int SafetyCartons,
    int SafetyDays, int TransitDays, decimal OpeningStock, decimal InboundCartons, decimal ExpiredCartons,
    decimal PriorConsumption, decimal UsableStock, decimal NetRequirement, decimal ClosingStock,
    int? FixedProduction, string[] Warnings, decimal DeferredCartons = 0, int MinimumRemainingDays = 0,
    int? ShelfLifeDays = null);

public static class ProductionSupply
{
    private sealed class Lot(decimal quantity, int ready, int sellThrough)
    {
        public decimal Remaining = quantity;
        public int Ready = ready;
        public int SellThrough = sellThrough;
    }

    // Keep one FEFO ledger per SKU and destination for the whole horizon. A transfer
    // still on the road is introduced once, on its projected arrival date.
    public static Dictionary<(DateOnly Month, Guid ProductId, Guid WarehouseId), ProductionSupplyBreakdown> Net(
        ProductionSupplySnapshot snapshot, IEnumerable<ProductionSupplyRequest> requests)
    {
        var result = new Dictionary<(DateOnly, Guid, Guid), ProductionSupplyBreakdown>();
        // Pallets from the same batch and departure day share one consumption window.
        var lots = snapshot.Lots.Where(x => x.Cartons > 0)
            .GroupBy(x => (x.ProductId, x.WarehouseId, x.ExpirationDate, x.DispatchedOn, x.ReadyOn))
            .Select(g => g.First() with { Cartons = g.Sum(x => x.Cartons) })
            .ToLookup(x => (x.ProductId, x.WarehouseId));
        foreach (var group in requests.GroupBy(x => (x.ProductId, x.WarehouseId)))
        {
            var rows = group.OrderBy(x => x.Month).ToArray();
            var life = snapshot.ShelfLife.GetValueOrDefault(group.Key.ProductId) ?? new ProductionShelfLife(null, 0);
            var cursor = snapshot.Today;
            var ledger = new List<Lot>();
            bool overdue = false;
            foreach (var lot in lots[group.Key])
            {
                var ready = lot.ReadyOn?.DayNumber ??
                    (lot.DispatchedOn is { } sent ? sent.DayNumber + rows[0].TransitDays : cursor.DayNumber - 1);
                // Do not treat an overdue dispatch as a confirmed receipt.
                if (lot.DispatchedOn.HasValue && ready < cursor.DayNumber) { overdue = true; continue; }
                ledger.Add(new Lot(lot.Cartons, ready, lot.ExpirationDate.DayNumber - life.MinimumRemainingDays));
            }

            foreach (var row in rows)
            {
                var (start, end) = ProductionForecast.Window(row.Month, row.StartDate, row.EndDate);
                if (row.Month.Day != 1 || start < cursor || end < start || row.Month.Year >= 9999 || row.Forecast < 0 ||
                    result.ContainsKey((row.Month, row.ProductId, row.WarehouseId)) ||
                    row.PriorMonthlyDemand is < 0 || row.FixedProduction is < 0 || row.EffectiveProduction is < 0 ||
                    row.TransitDays is < 0 or > 365 || row.SafetyDays is < 0 or > 365)
                    throw InventoryOperationException.Validation("Kỳ hoặc tham số tính nhu cầu sản xuất không hợp lệ.");
                var next = end.AddDays(1);
                var days = next.DayNumber - start.DayNumber;
                var monthDays = DateTime.DaysInMonth(row.Month.Year, row.Month.Month);
                // Forecast covers just the selected days. Remove repeating-decimal noise
                // from proration before rounding a whole safety target up to cartons.
                var safetyDemand = row.Forecast * row.SafetyDays / days;
                var safety = Whole(days == monthDays ? safetyDemand : decimal.Round(safetyDemand, 12));
                var priorDemand = row.PriorMonthlyDemand ?? row.Forecast * monthDays / days;
                var warnings = new List<string>(snapshot.Warnings);
                if (overdue)
                    warnings.Add("Có chuyến đã quá ngày dự kiến nhận. Không trừ lượng chưa xác nhận này.");
                if (life.ShelfLifeDays is { } shelf && shelf <= life.MinimumRemainingDays + row.TransitDays)
                    warnings.Add("Hạn dùng có thể không đủ sau vận chuyển và mức hạn dùng tối thiểu.");
                else if (safety > 0 && life.ShelfLifeDays is { } lifetime &&
                         lifetime - life.MinimumRemainingDays - row.TransitDays < row.SafetyDays)
                    warnings.Add("Số ngày tồn an toàn vượt thời gian sử dụng còn lại sau vận chuyển.");

                ledger.Sort((a, b) => a.SellThrough.CompareTo(b.SellThrough));
                var opening = ledger.Where(x => x.Ready < cursor.DayNumber).Sum(x => x.Remaining);
                var incoming = ledger.Where(x => x.Ready >= cursor.DayNumber && x.Ready < next.DayNumber)
                    .Sum(x => x.Remaining);
                decimal prior = 0, expired = 0, used = 0;
                // Uniform daily demand is only a consumption proxy, not the factory schedule.
                // Difference cumulative targets to avoid rounding a monthly demand up every day.
                for (var day = cursor; day < next && ledger.Count != 0; day = day.AddDays(1))
                {
                    var before = day < start;
                    var demand = before ? priorDemand : row.Forecast;
                    var length = before ? DateTime.DaysInMonth(day.Year, day.Month) : days;
                    var elapsed = before ? day.Day : day.DayNumber - start.DayNumber + 1;
                    var need = Cumulative(demand, elapsed, length) - Cumulative(demand, elapsed - 1, length);
                    foreach (var lot in ledger)
                    {
                        if (lot.Ready > day.DayNumber) continue;
                        if (lot.SellThrough < day.DayNumber)
                        {
                            expired += lot.Remaining;
                            lot.Remaining = 0;
                            continue;
                        }
                        var take = Math.Min(need, lot.Remaining);
                        lot.Remaining -= take;
                        need -= take;
                        if (before) prior += take; else used += take;
                    }
                    ledger.RemoveAll(x => x.Remaining <= 0);
                }
                // Safety stock needs to remain eligible on the day after this window.
                foreach (var lot in ledger.Where(x => x.Ready < next.DayNumber && x.SellThrough < next.DayNumber))
                {
                    expired += lot.Remaining;
                    lot.Remaining = 0;
                }
                var remaining = ledger.Where(x => x.Ready < next.DayNumber).Sum(x => x.Remaining);
                var shortage = Math.Max(0, row.Forecast - used);
                var deferred = shortage > 0 ? Math.Max(0, remaining - safety) : 0;
                if (deferred > 0) warnings.Add("Hàng đến muộn trong tháng được chuyển sang kỳ sau để tránh bù trừ ngược ngày.");
                var usable = Math.Max(0, opening + incoming - expired - prior - deferred);
                var net = Math.Max(0, row.Forecast + safety - usable);
                var suggested = Whole(net);
                // A published date range overrides the baseline only when projecting
                // available stock. Keep the original plan quantity visible for review.
                var produced = row.EffectiveProduction ?? row.FixedProduction ?? suggested;
                if (row.EffectiveProduction.HasValue && produced != (row.FixedProduction ?? suggested))
                    warnings.Add($"Tồn cuối tháng tính theo {produced} thùng sau khi ghép lịch theo khoảng ngày đã công bố.");
                var surplus = Math.Max(0, produced - shortage);
                if (produced < shortage) warnings.Add("Kế hoạch cố định không đủ đáp ứng nhu cầu dự báo.");
                else if (remaining + surplus < safety) warnings.Add("Kế hoạch cố định chưa đủ duy trì tồn an toàn.");
                if (expired > 0) warnings.Add("Đã loại phần tồn quá hạn hoặc không còn đủ hạn dùng tối thiểu.");
                if (surplus > 0)
                {
                    // Assume the last surplus arrives at period end, after time in transit.
                    var sellThrough = life.ShelfLifeDays is { } shelfDays
                        ? next.DayNumber - 1 - row.TransitDays + shelfDays - life.MinimumRemainingDays : int.MaxValue;
                    ledger.Add(new Lot(surplus, next.DayNumber - 1, sellThrough));
                }
                result.Add((row.Month, row.ProductId, row.WarehouseId), new(suggested, row.Forecast, safety,
                    row.SafetyDays, row.TransitDays, opening, incoming, expired, prior, usable, net, remaining + surplus,
                    row.FixedProduction, warnings.ToArray(), deferred, life.MinimumRemainingDays, life.ShelfLifeDays));
                cursor = next;
            }
        }
        return result;
    }

    private static decimal Cumulative(decimal monthly, int day, int length) =>
        day == length ? monthly : Math.Min(monthly, decimal.Round(monthly * day / length, 10));

    private static int Whole(decimal value) => value <= int.MaxValue ? (int)Math.Ceiling(value)
        : throw InventoryOperationException.Validation("Nhu cầu sản xuất vượt giới hạn số thùng.");
}
