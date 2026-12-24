using FSCM.Application.Features.Inventory;
using FSCM.Domain.Entities;

namespace FSCM.Application.Features.ProductionPlanning;

/// <summary>One shared capacity ledger for each calendar month. No stock or demand is changed here.</summary>
public static class ProductionScheduler
{
    // A carton travels from its SKU/warehouse request via a working day to a shared
    // line/day slot. Reverse edges let a later request move earlier assignments
    // without reducing their total, violating transit dates or exceeding a daily limit.
    private sealed class Edge(Node target, int free)
    {
        public readonly Node Target = target;
        public int Free = free;
        public Edge Reverse = null!;
        public Node Source => Reverse.Target;
        public int Assigned => Reverse.Free;
        public void Send(int quantity)
        {
            Free -= quantity;
            Reverse.Free += quantity;
        }
    }

    private sealed class Node
    {
        private readonly List<Edge> edges = [];

        public Edge Connect(Node next, int capacity)
        {
            var edge = new Edge(next, capacity);
            edge.Reverse = new Edge(this, 0) { Reverse = edge };
            edges.Add(edge);
            next.edges.Add(edge.Reverse);
            return edge;
        }

        // Search only after ordinary spreading and redistribution fail. Breadth-first
        // traversal favours fewer moves, with calendar and line order breaking ties.
        public int Reassign(Node end, int left)
        {
            while (left > 0)
            {
                var queue = new Queue<Node>();
                var previous = new Dictionary<Node, Edge?> { [this] = null };
                queue.Enqueue(this);
                while (!previous.ContainsKey(end) && queue.TryDequeue(out var node))
                    foreach (var edge in node.edges)
                        if (edge.Free > 0 && previous.TryAdd(edge.Target, edge))
                            queue.Enqueue(edge.Target);

                if (!previous.ContainsKey(end)) break;
                var path = new List<Edge>();
                for (var edge = previous[end]; edge != null; edge = previous[edge.Source])
                    path.Add(edge);
                var moved = Math.Min(left, path.Min(edge => edge.Free));
                foreach (var edge in path) edge.Send(moved);
                left -= moved;
            }
            return left;
        }
    }

    private sealed record Assignment(ProductionPlanLine Line, int[] Days, int[] Targets,
        Dictionary<string, Edge?[]> Loads, ScheduleResult Schedule);

    public static Dictionary<ProductionPlanLine, ScheduleResult> Arrange(
        IEnumerable<ProductionPlanLine> rows, ProductionPlanningOptions options, FactoryStandards? standards,
        Func<ProductionPlanLine, ProductionSupplyBreakdown> supply, ProductionPlan? plan = null)
    {
        options.Validate();
        var results = new Dictionary<ProductionPlanLine, ScheduleResult>();
        var packed = standards?.PackedProducts.ToHashSet();
        var rules = standards?.Lines.ToDictionary(l => l.Code, l => l.ProductIds.ToHashSet());
        string[] Eligible(Guid id) => rules?.Where(x => x.Value.Count == 0 || x.Value.Contains(id))
            .Select(x => x.Key).Where(code => options.DailyLineCapacity.GetValueOrDefault(code, 1) > 0)
            .Order(StringComparer.Ordinal).ToArray() ?? [];

        foreach (var month in rows.GroupBy(x => x.Month))
        {
            var length = DateTime.DaysInMonth(month.Key.Year, month.Key.Month);
            var dates = ProductionForecast.DayOffsets(month.Key, plan).Where(d =>
                !options.DaysOff.Contains(month.Key.AddDays(d).DayOfWeek)
                && !options.Holidays.Contains(month.Key.AddDays(d))).ToArray();
            var end = new Node();
            var slots = new Dictionary<(string, int), Edge>();
            var assignments = new List<Assignment>();
            // Schedule the most constrained products first. Break ties consistently across re-runs.
            var queue = month.Select(line => (line, eligible: Eligible(line.ProductId)))
                .OrderBy(x => x.eligible.Length).ThenByDescending(x => x.line.TransitDays)
                .ThenBy(x => x.line.Sku, StringComparer.Ordinal).ThenBy(x => x.line.WarehouseCode, StringComparer.Ordinal);
            foreach (var (line, eligible) in queue)
            {
                var net = supply(line);
                // Custom dates bound production. The warehouse can receive a shipment after
                // the selected end date, even for a one-day run at the end of the month.
                var days = plan?.Period == "range" ? dates : dates.Where(d => d + line.TransitDays < length).ToArray();
                var warnings = new List<string>();
                var qty = line.PlannedCartons;
                var blocked = false;
                line.DailyCartons = new int[length];
                if (qty > 0)
                {
                    if (days.Length == 0)
                        throw InventoryOperationException.Validation(
                            $"Không còn ngày làm việc phù hợp trong kỳ đã chọn cho kho {line.WarehouseCode} vào tháng {line.Month:MM/yyyy}.");
                    if (qty > days.Length * 9999)
                        throw InventoryOperationException.Validation($"Số thùng {line.Sku} vượt giới hạn 9.999 thùng mỗi ngày làm việc tại {line.WarehouseCode}.");
                    if (standards is null)
                        warnings.Add("Chưa đồng bộ được quy chuẩn từ nhà máy. Lịch chỉ là dự kiến, cần kiểm tra dây chuyền trước khi duyệt.");
                    else if (packed?.Contains(line.ProductId) != true)
                    {
                        warnings.Add("Thiếu quy chuẩn đóng gói của SKU tại nhà máy.");
                        blocked = true;
                    }
                    if (standards is not null && eligible.Length == 0)
                    {
                        warnings.Add("Không có dây chuyền hoạt động cho phép sản xuất SKU này.");
                        blocked = true;
                    }
                    if (net.ShelfLifeDays is int life && life - line.TransitDays < net.MinimumRemainingDays)
                    {
                        warnings.Add("Hạn dùng còn lại khi đến kho thấp hơn mức yêu cầu.");
                        blocked = true;
                    }
                    if (eligible.Any(x => !options.DailyLineCapacity.ContainsKey(x)))
                        warnings.Add("Thiếu công suất ngày của một số dây chuyền. Cần kiểm tra trước khi duyệt.");
                }
                var request = new Node();
                var loads = eligible.ToDictionary(code => code, _ => new Edge?[length]);
                var limits = new Edge[length];
                var targets = new int[length];
                var left = qty;
                int Place(int d, int amount)
                {
                    var start = amount;
                    foreach (var code in eligible.OrderByDescending(options.DailyLineCapacity.ContainsKey)
                                 .ThenByDescending(c => slots[(c, d)].Free))
                    {
                        var slot = slots[(code, d)];
                        var n = Math.Min(amount, Math.Min(slot.Free, limits[d].Free));
                        if (n <= 0) continue;
                        limits[d].Send(n);
                        loads[code][d]!.Send(n);
                        slot.Send(n);
                        amount -= n;
                        if (amount == 0) break;
                    }
                    return start - amount;
                }
                if (qty > 0)
                {
                    var phase = (uint)(line.ProductId.GetHashCode() ^ line.WarehouseId.GetHashCode()) % (uint)days.Length;
                    for (var i = 0; i < days.Length; i++)
                    {
                        var d = days[i];
                        targets[d] = ((i + 1) * qty + (int)phase) / days.Length - (i * qty + (int)phase) / days.Length;
                        if (blocked || eligible.Length == 0) continue;
                        var day = new Node();
                        limits[d] = request.Connect(day, 9999);
                        foreach (var code in eligible)
                        {
                            if (!slots.TryGetValue((code, d), out var slot))
                                slots[(code, d)] = slot = new Node().Connect(end,
                                    options.DailyLineCapacity.GetValueOrDefault(code, int.MaxValue));
                            loads[code][d] = day.Connect(slot.Source, 9999);
                        }
                        left -= Place(d, targets[d]);
                    }
                    if (!blocked && eligible.Length > 0 && left > 0)
                    {
                        foreach (var d in days)
                        {
                            left -= Place(d, left);
                            if (left == 0) break;
                        }
                        if (left > 0 && slots.Values.Any(s => s.Free > 0))
                            left = request.Reassign(end, left);
                    }
                    if (left > 0 && standards is not null)
                    {
                        warnings.Add($"Còn {left} thùng chưa xếp được lên dây chuyền. Cần giảm lượng hoặc lập lại sau khi cập nhật quy chuẩn, công suất.");
                        blocked = true;
                    }
                }
                assignments.Add(new(line, days, targets, loads,
                    new(days.Length, line.TransitDays, [], warnings.ToArray(), left, blocked)));
            }

            // Collect the final loads after all moves. Only the draft daily totals
            // include unassigned cartons; never attribute them to a production line.
            foreach (var (line, days, targets, loads, schedule) in assignments)
            {
                var active = new List<ProductionLineLoad>();
                foreach (var (code, edges) in loads)
                {
                    var daily = edges.Select(edge => edge?.Assigned ?? 0).ToArray();
                    var total = daily.Sum();
                    if (total == 0) continue;
                    foreach (var d in days) line.DailyCartons[d] += daily[d];
                    active.Add(new(code, total, daily,
                        options.DailyLineCapacity.TryGetValue(code, out var cap) ? cap : null));
                }
                var remaining = schedule.UnassignedCartons;
                foreach (var d in days)
                {
                    var add = Math.Min(remaining, Math.Max(0, targets[d] - line.DailyCartons[d]));
                    line.DailyCartons[d] += add;
                    remaining -= add;
                }
                results.Add(line, schedule with { Lines = active.ToArray() });
            }
        }
        return results;
    }
}
