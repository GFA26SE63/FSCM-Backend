using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FSCM.Application.Features.DeliveryWaves;
using FSCM.Application.Features.Picking;

namespace FSCM.Persistence.WarehouseWork;

internal sealed record ProductionSupplyChanges(byte[] Digest, Dictionary<int, ProductionDeliverySupply[]> Replacements);

public interface IProductionSupplyCheckpoint
{
    Task<ProductionDeliverySupply[]?> LoadAsync(string scope, CancellationToken ct);
    Task SaveAsync(string scope, ProductionDeliverySupply[] rows, CancellationToken ct);
}

// One configured factory per application. Each gateway receives its own array of immutable records.
public sealed class ProductionSupplyCache(IProductionSupplyCheckpoint? checkpoint = null)
{
    private const int Slots = 128;
    private const int Size = SHA256.HashSizeInBytes;
    private readonly SemaphoreSlim gate = new(1, 1);
    private Snapshot? current;

    private sealed record Snapshot(string Origin, string Version, byte[] Hashes, ProductionDeliverySupply[] Rows);

    internal async Task<ProductionDeliverySupply[]> ReadAsync(HttpClient http, IProductionSupplyVersion version,
        Func<byte[], Task<ProductionSupplyChanges>> changes, Func<Task<ProductionDeliverySupply[]>> legacy,
        CancellationToken ct)
    {
        var key = http.DefaultRequestHeaders.TryGetValues("X-Traceability-Key", out var values)
            ? string.Join(",", values) : "";
        var origin = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{http.BaseAddress}|{key}")));
        await gate.WaitAsync(ct);
        try
        {
            var local = await version.ReadAsync(ct);
            var prior = current?.Origin == origin ? current : null;
            if (prior != null && prior.Version == local) return [.. prior.Rows];

            // A persisted baseline only supplies cursor hashes. Never return disk data without
            // verifying the complete result against the current factory response.
            if (prior == null && checkpoint != null && await checkpoint.LoadAsync(origin, ct) is { } saved)
            {
                try { prior = Build(origin, string.Empty, saved); }
                catch (PickingOperationException) { /* Incompatible baseline. Fetch a fresh snapshot. */ }
            }

            Snapshot next;
            try
            {
                var update = await changes(prior?.Hashes ?? []);
                if (update.Digest is not { Length: Size } || update.Replacements == null ||
                    update.Replacements.Any(x => x.Key < 0 || x.Key >= Slots || x.Value is null ||
                        x.Value.Any(row => row == null || Slot(row) != x.Key)))
                    throw Invalid();
                var kept = prior?.Rows.Where(row => !update.Replacements.ContainsKey(Slot(row))) ?? [];
                next = Build(origin, local, kept.Concat(update.Replacements.Values.SelectMany(rows => rows)));
                // Never publish a partial snapshot (missing tombstone, dropped chunk, invalid hash).
                if (!SHA256.HashData(next.Hashes).AsSpan().SequenceEqual(update.Digest)) throw Invalid();
            }
            catch (PickingOperationException error) when (error.Code == "not_found")
            {
                // Rolling upgrade: an older factory only has the original GET endpoint.
                next = Build(origin, local, await legacy());
            }
            ct.ThrowIfCancellationRequested();
            if (checkpoint != null && (prior == null || !next.Hashes.AsSpan().SequenceEqual(prior.Hashes)))
                await checkpoint.SaveAsync(origin, next.Rows, ct);
            ct.ThrowIfCancellationRequested();
            current = next;
            return [.. next.Rows];
        }
        finally { gate.Release(); }
    }

    private static int Slot(ProductionDeliverySupply row) => row.ReadyAtWarehouseDate.DayNumber / 7 % Slots;

    private static Snapshot Build(string origin, string version, IEnumerable<ProductionDeliverySupply> supply)
    {
        var rows = supply.ToArray();
        var ids = new HashSet<Guid>();
        if (rows.Any(row => row == null || row.Id == Guid.Empty || !ids.Add(row.Id) ||
            row.ProductId == Guid.Empty || row.DestinationWarehouseId == Guid.Empty || row.ReadyAtWarehouseDate == default ||
            row.PlanId == null || row.PlanId == Guid.Empty || row.Version < 1 || row.Status is not ("Published" or "Cancelled") ||
            row.Quantity < 0 || row.ReceivedQuantity < 0 || row.PlannedQuantity < row.ReceivedQuantity ||
            row.Quantity > row.PlannedQuantity - row.ReceivedQuantity ||
            row.Status == "Cancelled" && row.Quantity != 0)) throw Invalid();
        var ordered = rows.OrderBy(x => x.ReadyAtWarehouseDate).ThenBy(x => x.Id).ToArray();
        var hashes = new byte[Slots * Size];
        foreach (var week in ordered.GroupBy(Slot))
            SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(week.ToArray(), JsonSerializerOptions.Web),
                hashes.AsSpan(week.Key * Size, Size));
        return new(origin, version, hashes, ordered);
    }

    private static PickingOperationException Invalid() =>
        PickingOperationException.BadGateway("Dữ liệu thay đổi nguồn sản xuất không đầy đủ hoặc không hợp lệ.");
}
