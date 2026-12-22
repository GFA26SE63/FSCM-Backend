using System.Text.Json;
using FSCM.Application.Features.DeliveryWaves;
using FSCM.Application.Features.Orders;
using FSCM.Domain.Allocation;
using FSCM.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace FSCM.Persistence.DeliveryWaves;

public sealed partial class DeliveryPlanningStore
{
    private const string TraceAction = DeliveryPlanningTrace.Action;
    private sealed record DeliveryTraceInput(DeliveryPlan Plan, DeliveryQueueOrder Input, int Rank, DeliveryQueuePlan Output);

    // Persist only proposals that changed the plan, in the same transaction as their waves.
    // Idle sweeps produce no new history and reads never touch live inventory or routes.
    private async Task SavePlanningTraces(List<DeliveryTraceInput> changed, Guid runId, Guid? actor,
        int orderCount, AllocationWeights weights, CancellationToken ct)
    {
        if (changed.Count == 0) return;
        var warehouseIds = changed.SelectMany(x => x.Input.Supply).Where(x => x.Candidate is null)
            .Select(x => x.WarehouseId).Distinct().ToArray();
        var codes = await db.WarehouseRecords.AsNoTracking().Where(x => warehouseIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => x.Code, ct);
        foreach (var (plan, input, rank, output) in changed)
        {
            var available = output.Available.ToDictionary(x => x.Key, x => x.Quantity);
            var products = input.Demand.Select(x => x.ProductId).ToHashSet();
            var sources = input.Supply.Where(s => products.Contains(s.ProductId)).Select(s => new DeliveryTraceSource(
                s.Key, s.ProductId, s.WarehouseId, s.Candidate?.WarehouseCode ?? codes.GetValueOrDefault(s.WarehouseId),
                s.Kind, s.Quantity, available[s.Key], s.AvailableDate, s.UsableThroughDate, s.SourceVersion,
                s.Candidate?.BatchId, s.Candidate?.BatchCode, s.Candidate?.DistanceMeters,
                s.Candidate?.EstimatedArrivalAt, s.Candidate?.ExpiresAt)).ToArray();
            var trace = new DeliveryPlanningTrace(runId, input.OrderCode, plan.PlannedAt!.Value, plan.CutoffAt,
                actor.HasValue, plan.Version, rank, orderCount, input.ReceivedAt, input.NotBeforeDate,
                output.Deliveries.Any(x => x.GroupId.HasValue), input.Demand, sources, weights, output.Selections, output.Deliveries);
            db.AuditLogRecords.Add(new() {
                Id = Guid.NewGuid(), UserAccountId = actor, EntityName = "DeliveryPlan", EntityId = plan.Id,
                Action = TraceAction, CreatedAt = trace.PlannedAt, NewValues = JsonSerializer.Serialize(trace)
            });
        }
    }

    public async Task<DeliveryPlanningTrace?> ReadPlanningTraceAsync(Guid orderId, Guid? runId, Guid actor,
        string role, CancellationToken ct)
    {
        DeliveryWaveRules.RequireStaff(role);
        await Accessible(orderId, actor, role, ct);
        var planId = await db.DeliveryPlans.Where(p => p.SalesOrderId == orderId).Select(p => (Guid?)p.Id).SingleOrDefaultAsync(ct);
        if (planId is null) return null;
        // Fetch the small version index separately to avoid transferring other runs' scoring matrices.
        var attempts = await db.Database.SqlQuery<DeliveryTraceAttempt>($"""
            SELECT ("NewValues"->>'RunId')::uuid AS "RunId", "CreatedAt" AS "PlannedAt",
                ("NewValues"->>'Version')::integer AS "Version"
            FROM "AUDIT_LOG"
            WHERE "EntityName" = 'DeliveryPlan' AND "EntityId" = {planId.Value} AND "Action" = {TraceAction}
            ORDER BY "Version" DESC
            """).ToArrayAsync(ct);
        var selected = runId ?? attempts.FirstOrDefault()?.RunId;
        if (selected is null) return null;
        var key = JsonSerializer.Serialize(new { RunId = selected.Value });
        var json = await db.AuditLogRecords.Where(x => x.EntityName == "DeliveryPlan" && x.EntityId == planId.Value &&
            x.Action == TraceAction && EF.Functions.JsonContains(x.NewValues!, key)).Select(x => x.NewValues).SingleOrDefaultAsync(ct);
        if (json is null) throw OrderOperationException.NotFound("Không tìm thấy lần lập lịch này của đơn.");
        return JsonSerializer.Deserialize<DeliveryPlanningTrace>(json)! with { Attempts = attempts };
    }
}
