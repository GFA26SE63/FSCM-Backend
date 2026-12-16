using FSCM.Application.Features.DeliveryWaves;
using FSCM.Application.Features.Orders;
using FSCM.Application.Features.WarehouseConfiguration;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;
using FSCM.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace FSCM.Persistence.DeliveryWaves;

public sealed class DeliveryPreparationService(DeliveryPlanningStore plans, OrderService orders, AppDbContext db,
    IWarehouseConfigurationStore configurations, TimeProvider clock, ILogger<DeliveryPreparationService> logger) : IDeliveryPreparationService
{
    public async Task<DeliveryPreparationBatch> RunAutomaticAsync(Guid? orderId, CancellationToken ct)
    {
        try { return await RunAsync(orderId, null, true, ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception error)
        {
            logger.LogError(error, "Automatic delivery planning or preparation deferred until the next sweep.");
            return new([]);
        }
    }

    public Task<DeliveryPreparationBatch> PrepareReadyAsync(Guid? orderId, Guid actor, string role, CancellationToken ct)
    {
        DeliveryWaveRules.RequireStaff(role);
        return RunAsync(orderId, actor, false, ct);
    }

    private async Task<DeliveryPreparationBatch> RunAsync(Guid? orderId, Guid? actor, bool automatic, CancellationToken ct)
    {
        // The DO switch controls execution only. Due orders still need planning
        // and expired holds still need releasing when automatic preparation is off.
        await plans.ReconcileAsync(ct);
        var settings = await DeliveryPreparationSettings.ReadAsync(configurations, ct);
        if (automatic && !settings.Enabled) return new([]);
        var today = DateOnly.FromDateTime(clock.GetUtcNow().ToOffset(TimeSpan.FromHours(7)).DateTime);
        var candidates = await (from wave in db.DeliveryWaves.AsNoTracking()
            join plan in db.DeliveryPlans.AsNoTracking() on wave.DeliveryPlanId equals plan.Id
            join root in db.SalesOrderRecords.AsNoTracking() on plan.SalesOrderId equals root.Id
            where (!orderId.HasValue || root.Id == orderId) && plan.Status == "Confirmed" && !plan.RequiresReconfirmation &&
                root.Status != OrderStatuses.Withdrawn && root.Status != OrderStatuses.Completed && wave.Status != "Cancelled" &&
                wave.DeliveryDate >= today && wave.DeliveryDate <= today.AddDays(7) &&
                (wave.ExecutionOrderId == null || db.SalesOrderRecords.Any(o => o.Id == wave.ExecutionOrderId &&
                    (o.Status == OrderStatuses.Allocating || o.Status == OrderStatuses.OutOfStock ||
                     o.Status == OrderStatuses.AllocationFailed || o.Status == OrderStatuses.AllocationConflict))) &&
                (!automatic || wave.NextPreparationAttemptAt == null || wave.NextPreparationAttemptAt <= clock.GetUtcNow())
            orderby wave.PreparationAttemptedAt, root.ServerReceivedAt, root.OrderCode, wave.Sequence
            select new { RootId = root.Id, WaveId = wave.Id, Actor = plan.ApprovedByUserId ?? root.CreatedByUserId }).ToArrayAsync(ct);
        var outcomes = new List<DeliveryPreparationOutcome>();
        foreach (var candidate in candidates)
        {
            ct.ThrowIfCancellationRequested();
            if (automatic && outcomes.Count >= 100) break;
            var performedBy = actor ?? candidate.Actor;
            try
            {
                var plan = await plans.GetAsync(candidate.RootId, performedBy, SystemRoles.Admin, ct);
                var wave = plan.Waves.SingleOrDefault(w => w.Id == candidate.WaveId);
                if (wave?.CanPrepare != true) continue;
                outcomes.Add(await ExecuteAsync(plan.SalesOrderId, wave.Id, wave.Version, performedBy, SystemRoles.Admin, automatic, ct));
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception error)
            {
                logger.LogError(error, "Could not prepare delivery wave {WaveId}", candidate.WaveId);
                var message = error is OrderOperationException operation ? operation.Message : "Chuẩn bị DO bị gián đoạn; hệ thống sẽ thử lại.";
                await RecordOutcome(candidate.WaveId, performedBy, automatic, message, settings, ct);
                outcomes.Add(new(candidate.RootId, candidate.WaveId, null, false, message));
            }
        }
        return new(outcomes);
    }

    public async Task<DeliveryPlanResult> PrepareAsync(Guid orderId, Guid waveId, int version, Guid actor, string role, CancellationToken ct)
    {
        DeliveryWaveRules.RequireStaff(role);
        await plans.GetAsync(orderId, actor, role, ct);
        try { await ExecuteAsync(orderId, waveId, version, actor, role, false, ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception error) when (error is not OrderOperationException)
        {
            logger.LogError(error, "Staff preparation interrupted for delivery wave {WaveId}", waveId);
            await RecordOutcome(waveId, actor, false, "Chuẩn bị DO bị gián đoạn; hệ thống sẽ thử lại hoặc nhân viên có thể thử lại ngay.",
                await DeliveryPreparationSettings.ReadAsync(configurations, ct), ct);
        }
        return await plans.GetAsync(orderId, actor, role, ct);
    }

    private async Task<DeliveryPreparationOutcome> ExecuteAsync(Guid orderId, Guid waveId, int version, Guid actor,
        string role, bool automatic, CancellationToken ct)
    {
        var executionId = await plans.PrepareAsync(orderId, waveId, version, actor, role,
            async (root, wave, lines, token) => (await orders.CreateAsync(new(wave.Id, root.RetailerId, null,
                wave.DeliveryDate, root.DeliveryAddress, root.Note,
                lines.GroupBy(x => x.ProductId).Select(g => new CreateOrderLineData(g.Key, checked((int)g.Sum(x => x.Quantity)))).ToArray())
            {
                Execution = new(root.Id, wave.Id, wave.WarehouseId!.Value,
                    $"DO-{root.OrderCode}-{wave.Sequence:00}", root.ResponsibleSalesUserIdAtOrder, DeferAllocation: true)
            }, root.CreatedByUserId, token, SystemRoles.Admin)).Id, ct, automatic);
        var execution = await orders.GetAsync(executionId, actor, role, ct);
        if (DeliveryPreparationSettings.Retryable(execution.Status))
            execution = await orders.RetryAllocationAsync(executionId, execution.Version, actor, role, ct);
        var error = DeliveryPreparationSettings.Retryable(execution.Status)
            ? execution.Status == OrderStatuses.OutOfStock ? "Chưa phân bổ đủ lô đạt điều kiện; kiểm tra nguồn hàng và thử lại."
                : "Phân bổ chưa thành công; hệ thống sẽ thử lại hoặc nhân viên có thể thử lại ngay."
            : null;
        await RecordOutcome(waveId, actor, automatic, error, await DeliveryPreparationSettings.ReadAsync(configurations, ct), ct);
        return new(orderId, waveId, executionId, error is null, error);
    }

    private Task RecordOutcome(Guid waveId, Guid actor, bool automatic, string? error, DeliveryPreparationSettings settings, CancellationToken ct) =>
        plans.RecordPreparationOutcomeAsync(waveId, actor, automatic, error, settings, ct);
}
