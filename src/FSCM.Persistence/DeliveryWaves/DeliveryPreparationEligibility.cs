using FSCM.Application.Features.DeliveryWaves;
using FSCM.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace FSCM.Persistence.DeliveryWaves;

public sealed partial class DeliveryPlanningStore
{
    internal Task RecordPreparationOutcomeAsync(Guid waveId, Guid actor, bool automatic, string? error,
        DeliveryPreparationSettings settings, CancellationToken ct) => Atomic(async token =>
    {
        var wave = await db.DeliveryWaves.SingleOrDefaultAsync(w => w.Id == waveId, token);
        if (wave is null) return;
        var execution = wave.ExecutionOrderId.HasValue
            ? await db.SalesOrderRecords.SingleAsync(o => o.Id == wave.ExecutionOrderId, token) : null;
        // Use the same reservation lock as allocation so a stale failure cannot overwrite success.
        var message = execution is not null && !DeliveryPreparationSettings.Retryable(execution.Status) ? null : error;
        if (message?.Length > 1000) message = message[..1000];
        wave.PreparationAttemptedAt = clock.GetUtcNow();
        wave.NextPreparationAttemptAt = message is null ? null : clock.GetUtcNow().AddMinutes(settings.RetryMinutes);
        wave.PreparationError = message;
        db.AuditLogRecords.Add(new() { Id = Guid.NewGuid(), EntityName = "DeliveryWave", EntityId = waveId,
            UserAccountId = automatic ? null : actor, Action = automatic ? "AutomaticPreparation" : "StaffPreparation",
            Reason = message ?? "DO đã được chuẩn bị; giữ nguyên bước duyệt lô và giá.", CreatedAt = clock.GetUtcNow() });
        await db.SaveChangesAsync(token);
    }, ct);

    private string? PreparationBlock(DeliveryPlan plan, DeliveryWave wave, SalesOrder? execution,
        DeliveryWaveLineResult[] lines, bool physical, DeliveryPreparationSettings settings)
    {
        if (wave.Status == "Cancelled") return "Đợt đã hủy.";
        if (execution is not null && !DeliveryPreparationSettings.Retryable(execution.Status)) return "DO đã được xử lý.";
        if (plan.Status != "Confirmed" || plan.RequiresReconfirmation) return "Cần lịch đã duyệt và retailer xác nhận hợp lệ.";
        if (!HoldCurrent(plan, clock.GetUtcNow())) return "Cần giữ lại nguồn hàng.";
        if (DeliveryOperationsRules.DeadlinePassed(AcceptedTerms(plan).LatestArrivalDate, clock.GetUtcNow())) return "Đã quá hạn nhận hàng.";
        if (!wave.WarehouseId.HasValue || !wave.DeliveryDate.HasValue) return "Chờ xác định kho và ngày giao.";
        if (AcceptedTerms(plan).LatestArrivalDate.HasValue && wave.DeliveryDate > AcceptedTerms(plan).LatestArrivalDate) return "Ngày giao vượt hạn nhận đã xác nhận.";
        if (wave.DeliveryDate < Today) return "Ngày giao đã qua; cần điều phối lại.";
        if (settings.OpensAt(wave.DeliveryDate, wave.SlotStart) > clock.GetUtcNow()) return "Chưa tới thời điểm chuẩn bị DO.";
        if (AcceptedTerms(plan).BookingRequired && (wave.BookingStatus != "Confirmed" ||
            !DeliveryOperationsRules.ValidBooking(wave.DeliveryDate, wave.BookingReference, wave.SlotStart, wave.SlotEnd) || wave.SlotEnd <= clock.GetUtcNow()))
            return "Chờ booking hợp lệ được xác nhận.";
        if (lines.Length == 0 || lines.Any(l => l.SourceKind != "Inventory")) return "Chờ nhập kho và đối soát hàng thực tế.";
        if (!physical) return "Chưa đủ tồn kho thực tế thuộc nguồn đã giữ.";
        return null;
    }
}
