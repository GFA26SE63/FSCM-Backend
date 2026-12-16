using System.Text.Json;
using FSCM.Application.Features.WarehouseConfiguration;

namespace FSCM.Application.Features.DeliveryWaves;

public sealed record DeliveryPreparationSettings(bool Enabled = true, int LeadHours = 24, int RetryMinutes = 15)
{
    public const string Key = "delivery.preparation";
    public static DeliveryPreparationSettings Parse(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty("enabled", out var enabled) ||
            enabled.ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
            !value.TryGetProperty("leadHours", out var lead) || lead.ValueKind != JsonValueKind.Number || !lead.TryGetInt32(out var hours) || hours is < 0 or > 168 ||
            !value.TryGetProperty("retryMinutes", out var retry) || retry.ValueKind != JsonValueKind.Number || !retry.TryGetInt32(out var minutes) || minutes is < 1 or > 1440)
            throw WarehouseConfigurationOperationException.Validation("Chuẩn bị DO cần bật/tắt, 0–168 giờ chuẩn bị trước và 1–1440 phút thử lại.");
        return new(enabled.GetBoolean(), hours, minutes);
    }

    public static async Task<DeliveryPreparationSettings> ReadAsync(IWarehouseConfigurationStore store, CancellationToken ct)
    {
        var current = await store.FindCurrentConfigurationAsync(Key, ct);
        if (current is null) return new();
        using var json = JsonDocument.Parse(current.ConfigValue);
        return Parse(json.RootElement);
    }

    public DateTimeOffset? OpensAt(DateOnly? date, DateTimeOffset? slotStart = null) => date.HasValue
        ? (slotStart ?? new DateTimeOffset(date.Value.ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(7))).AddHours(-LeadHours)
        : null;
    public static bool Retryable(string? status) => status is "Allocating" or "OutOfStock" or "AllocationFailed" or "AllocationConflict";
}

public sealed record DeliveryPreparationOutcome(Guid SalesOrderId, Guid WaveId, Guid? ExecutionOrderId, bool Prepared, string? Error);
public sealed record DeliveryPreparationBatch(IReadOnlyCollection<DeliveryPreparationOutcome> Results)
{
    public int Prepared => Results.Count(x => x.Prepared);
    public int Failed => Results.Count(x => !x.Prepared);
}

public interface IDeliveryPreparationService
{
    // Reconcile all due plans, then prepare eligible DOs if automatic preparation is enabled.
    Task<DeliveryPreparationBatch> RunAutomaticAsync(Guid? orderId, CancellationToken ct);
    Task<DeliveryPreparationBatch> PrepareReadyAsync(Guid? orderId, Guid actor, string role, CancellationToken ct);
    Task<DeliveryPlanResult> PrepareAsync(Guid orderId, Guid waveId, int version, Guid actor, string role, CancellationToken ct);
}
