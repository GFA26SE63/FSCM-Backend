using System.Globalization;
using System.Text.Json;
using FSCM.Application.Features.WarehouseConfiguration;

namespace FSCM.Application.Features.AllocationRuns;

public static class PurchaseOrderCutoffs
{
    private static readonly TimeSpan VietnamOffset = TimeSpan.FromHours(7);
    public const string ConfigurationKey = "allocation.cutoff_times";
    public static IReadOnlyList<string> Defaults { get; } = Array.AsReadOnly(new[] { "09:00", "13:00", "17:00" });

    public static string[] Parse(JsonElement value)
    {
        const string error = "Cần từ 1 đến 24 giờ chốt HH:mm, không trùng nhau và tăng dần theo giờ Việt Nam.";
        if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() is < 1 or > 24)
            throw WarehouseConfigurationOperationException.Validation(error);
        var slots = value.EnumerateArray().Select(item => item.ValueKind == JsonValueKind.String ? item.GetString() : null).ToArray();
        if (slots.Any(slot => slot is null || !TimeOnly.TryParseExact(slot, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)) ||
            slots.Zip(slots.Skip(1)).Any(pair => string.CompareOrdinal(pair.First, pair.Second) >= 0))
            throw WarehouseConfigurationOperationException.Validation(error);
        return slots.Select(slot => slot!).ToArray();
    }

    public static async Task<string[]> ReadAsync(IWarehouseConfigurationStore configurations, CancellationToken ct)
    {
        var current = await configurations.FindCurrentConfigurationAsync(ConfigurationKey, ct);
        if (current is null) return Defaults.ToArray();
        using var json = JsonDocument.Parse(current.ConfigValue);
        return Parse(json.RootElement);
    }

    public static DateTimeOffset For(DateTimeOffset submittedAt, IReadOnlyList<string>? slots = null)
    {
        var local = submittedAt.ToOffset(VietnamOffset);
        slots ??= Defaults;
        foreach (var slot in slots)
        {
            var cutoff = new DateTimeOffset(local.Date.Add(TimeOnly.ParseExact(slot, "HH:mm", CultureInfo.InvariantCulture).ToTimeSpan()), VietnamOffset);
            if (cutoff >= local) return cutoff.ToUniversalTime();
        }
        return new DateTimeOffset(local.Date.AddDays(1).Add(TimeOnly.ParseExact(slots[0], "HH:mm", CultureInfo.InvariantCulture).ToTimeSpan()), VietnamOffset).ToUniversalTime();
    }

    public static bool IsCutoff(DateTimeOffset cutoff)
    {
        var local = cutoff.ToOffset(VietnamOffset);
        return Defaults.Any(slot => local.TimeOfDay == TimeOnly.ParseExact(slot, "HH:mm", CultureInfo.InvariantCulture).ToTimeSpan());
    }
}

public sealed record QueuedPurchaseOrder(Guid OrderId, Guid ActorId, DateTimeOffset QueuedAt, DateTimeOffset CutoffAt);
public sealed record PurchaseOrderBatchLine(Guid OrderId, string RequestCode, string RetailerName,
    string Status, string? Failure, decimal ProposedTotal, Guid RunId)
{
    public string PurchaseOrderCode => RequestCode;
}
public sealed record PurchaseOrderBatch(DateTimeOffset CutoffAt, bool CanApprove, PurchaseOrderBatchLine[] Orders);

public interface IPurchaseOrderPlanner
{
    Task PlanPurchaseOrderAsync(Guid orderId, Guid actorUserId, DateTimeOffset cutoff, CancellationToken ct);
}

public interface IPurchaseOrderBatches
{
    Task<QueuedPurchaseOrder[]> ListDueAsync(DateTimeOffset now, CancellationToken ct);
    /// <summary>Queued requests submitted up to <paramref name="cutoff"/>, planned as one batch closed at that instant (manual run).</summary>
    Task<QueuedPurchaseOrder[]> ListQueuedAsync(DateTimeOffset cutoff, CancellationToken ct);
    Task<PurchaseOrderBatch[]> ListAsync(CancellationToken ct);
    Task<AllocationAttemptTrace> TraceAsync(Guid runId, CancellationToken ct);
    Task<string[]> GetCutoffTimesAsync(CancellationToken ct);
    Task<int> ApproveAsync(DateTimeOffset cutoff, Guid actor, CancellationToken ct);
}
