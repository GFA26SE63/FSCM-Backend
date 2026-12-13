using System.Text.Json;
using FSCM.Application.Features.DeliveryWaves;
using FSCM.Application.Features.Orders;
using FSCM.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace FSCM.Persistence.DeliveryWaves;

public sealed partial class DeliveryPlanningStore
{
    private async Task<DeliveryPlanResult> SaveDraftAsync(Guid orderId, UpdateDeliveryPlan request,
        Guid actor, string role, CancellationToken ct)
    {
        DeliveryWaveRules.RequireStaff(role);
        await Accessible(orderId, actor, role, ct);
        await ReconcileAsync(ct);
        if (request.Waves is null || request.Waves.Count > 100 || request.Note?.Length > 1000 || request.ShortageReason?.Length > 1000)
            throw OrderOperationException.Validation("Tối đa 100 đợt giao; lý do/ghi chú tối đa 1.000 ký tự.");
        await Atomic(async token => {
            var (order, plan) = await LoadPlan(orderId, token);
            DeliveryWaveRules.RequireVersion(plan, request.ExpectedVersion);
            if (plan.Status == "Queued")
            {
                if (request.Terms is null || request.Waves.Count != 0 || request.ProposedCancellations?.Count > 0)
                    throw OrderOperationException.Conflict("SO đang chờ phân bổ; chỉ sửa điều kiện giao tại bước này.");
                ApplyTerms(plan, request.Terms); plan.Version++; plan.UpdatedAt = clock.GetUtcNow();
                AddOperationAudit(plan, actor, "TermsUpdated", request); await db.SaveChangesAsync(token); return;
            }
            await EnsureCustomerSnapshot(plan, token);
            var old = await db.DeliveryWaves.Where(w => w.DeliveryPlanId == plan.Id && w.ExecutionOrderId == null && w.Status != "Cancelled").ToArrayAsync(token);
            var oldIds = old.Select(w => w.Id).ToArray();
            var before = new { plan.Version, Terms = TermsFor(plan), Cancellations = ProposedCancellations(plan),
                Waves = old.Select(w => new { w.Id, w.WarehouseId, w.DeliveryDate, w.BookingStatus, w.BookingReference, w.SlotStart, w.SlotEnd }).ToArray(),
                Lines = await db.DeliveryWaveLines.AsNoTracking().Where(l => oldIds.Contains(l.DeliveryWaveId))
                    .Select(l => new { l.DeliveryWaveId, l.ProductId, l.Quantity, l.SourceKey, l.SourceKind }).ToArrayAsync(token) };
            if (request.Terms is not null) ApplyTerms(plan, request.Terms);
            if (request.ShortageDisposition is { } disposition)
            {
                if (disposition is not ("Backorder" or "RequestExtension" or "CancelRemainder"))
                    throw OrderOperationException.Validation("Cách xử lý phần thiếu không hợp lệ.");
                plan.ShortageDisposition = disposition;
            }
            plan.ShortageReason = request.ShortageReason?.Trim() ?? plan.ShortageReason;
            var outstanding = await RemainingDemand(orderId, token, includeProposed: false);
            if (request.ProposedCancellations is { } cancellations)
            {
                if (cancellations.Any(c => c.Quantity <= 0 || decimal.Truncate(c.Quantity) != c.Quantity || outstanding.All(d => d.ProductId != c.ProductId)) ||
                    cancellations.GroupBy(c => c.ProductId).Any(g => g.Sum(c => c.Quantity) > outstanding.Single(d => d.ProductId == g.Key).Quantity))
                    throw OrderOperationException.Validation("Lượng đề xuất hủy phải là thùng nguyên dương trong phần SO chưa lập DO.");
                if (cancellations.Count > 0 && string.IsNullOrWhiteSpace(plan.ShortageReason))
                    throw OrderOperationException.Validation("Cần lý do đề xuất hủy phần thiếu để retailer xác nhận.");
                plan.ProposedCancellationsJson = JsonSerializer.Serialize(cancellations.GroupBy(c => c.ProductId)
                    .Select(g => new DeliveryCancellationInput(g.Key, g.Sum(c => c.Quantity))));
            }
            var demand = await RemainingDemand(orderId, token);
            var ids = request.Waves.Where(w => w.Id.HasValue).Select(w => w.Id!.Value).ToArray();
            if (ids.Distinct().Count() != ids.Length || ids.Any(id => old.All(w => w.Id != id)))
                throw OrderOperationException.Conflict("Đợt đã tạo DO, đã hủy, thuộc SO khác hoặc bị lặp; tải lại trước khi sửa.");
            if (request.Waves.Any(w => w.Lines is null || w.Lines.Count == 0 || w.WarehouseId.HasValue != w.DeliveryDate.HasValue ||
                w.Lines.Any(l => l.Quantity <= 0 || decimal.Truncate(l.Quantity) != l.Quantity || demand.All(d => d.ProductId != l.ProductId))))
                throw OrderOperationException.Validation("Mỗi đợt cần SKU hợp lệ, số thùng nguyên dương và đủ kho/ngày giao.");
            foreach (var d in demand)
            {
                var assigned = request.Waves.SelectMany(w => w.Lines).Where(l => l.ProductId == d.ProductId).Sum(l => l.Quantity);
                if (assigned > d.Quantity || (!request.ResolveSources && assigned != d.Quantity))
                    throw OrderOperationException.Conflict("Tổng từng SKU không được vượt nhu cầu SO chưa lập DO; không được làm mất số lượng.");
            }
            var next = (await db.DeliveryWaves.Where(w => w.DeliveryPlanId == plan.Id).MaxAsync(w => (int?)w.Sequence, token) ?? 0) + 1;
            var edits = request.Waves.Select(e => (Edit: e, Wave: e.Id.HasValue ? old.Single(w => w.Id == e.Id)
                : new DeliveryWave { Id = Guid.NewGuid(), DeliveryPlanId = plan.Id, Sequence = next++ })).ToList();
            var remainder = demand.Select(d => d with { Quantity = d.Quantity - request.Waves.SelectMany(w => w.Lines)
                .Where(l => l.ProductId == d.ProductId).Sum(l => l.Quantity) }).Where(d => d.Quantity > 0).ToArray();
            if (remainder.Length > 0)
            {
                var reusable = old.FirstOrDefault(w => w.WarehouseId is null && !ids.Contains(w.Id));
                edits.Add((new(reusable?.Id, null, null, remainder.Select(d => new DeliveryWaveLineResult(d.ProductId, d.Sku ?? "", d.Quantity, null, "Unscheduled")).ToArray()),
                    reusable ?? new() { Id = Guid.NewGuid(), DeliveryPlanId = plan.Id, Sequence = next++ }));
            }
            var retained = edits.Select(e => e.Wave.Id).ToArray();
            foreach (var removed in old.Where(w => !retained.Contains(w.Id))) CancelWave(removed, request.Note?.Trim() ?? "Bỏ đợt trên bản nháp; lượng còn lại được bố trí lại.");
            // Release cancelled booking keys before assigning a reference to its replacement.
            await db.SaveChangesAsync(token);
            IReadOnlyList<ProposedDelivery> resolved = [];
            if (request.ResolveSources && edits.Any(e => e.Edit.WarehouseId.HasValue))
            {
                var productIds = demand.Select(d => d.ProductId).ToArray();
                if (await HasPendingReceiptSync(productIds, token))
                    throw OrderOperationException.Conflict("Đang đối soát hàng nhập với nhà máy; thử lưu lại sau khi đồng bộ.");
                var forecast = await factory.ProductionSupplyAsync(Today, token);
                ValidateForecast(forecast);
                var supply = await SupplyAsync(order, forecast, token, plan);
                var manual = edits.Where(e => e.Edit.WarehouseId.HasValue).Select(e => new DeliveryManualWave(e.Wave.Id,
                    e.Edit.WarehouseId, e.Edit.DeliveryDate, e.Edit.Lines.GroupBy(l => l.ProductId)
                        .Select(g => demand.Single(d => d.ProductId == g.Key) with { Quantity = g.Sum(l => l.Quantity) }).ToArray())).ToArray();
                var scheduledDemand = demand.Select(d => d with { Quantity = manual.SelectMany(w => w.Demand)
                    .Where(l => l.ProductId == d.ProductId).Sum(l => l.Quantity) }).Where(d => d.Quantity > 0).ToArray();
                var claims = (await Commitments(plan.Id, token)).Concat(await LegacyTentativeClaims(token)).ToArray();
                resolved = DeliveryQueuePlanner.Propose([new(order.Id, order.ServerReceivedAt, order.OrderCode,
                    scheduledDemand, supply, Today, manual)], claims, await policy.WeightsAsync(token)).Single().Deliveries;
                foreach (var m in manual)
                    if (m.Demand.Any(d => resolved.Where(p => p.GroupId == m.Id && p.ProductId == d.ProductId && p.DeliveryDate == m.DeliveryDate && p.WarehouseId == m.WarehouseId)
                        .Sum(p => p.Quantity) != d.Quantity))
                        throw OrderOperationException.Conflict("Không đủ nguồn đạt FEFO/MLOR đúng kho và ngày đã chọn; giảm lượng, đổi lịch hoặc để phần còn lại chưa có lịch.");
            }
            foreach (var (edit, wave) in edits)
            {
                var existed = old.Any(w => w.Id == wave.Id);
                if (!existed) db.DeliveryWaves.Add(wave);
                else wave.Version++;
                wave.WarehouseId = edit.WarehouseId; wave.DeliveryDate = edit.DeliveryDate;
                ApplyBooking(plan, order, wave, edit.Booking);
                if (!wave.WarehouseId.HasValue && wave.BookingStatus == "Confirmed")
                    throw OrderOperationException.Validation("Phần chưa có lịch không được có booking đã xác nhận.");
                var previous = await db.DeliveryWaveLines.Where(l => l.DeliveryWaveId == wave.Id).ToArrayAsync(token);
                db.DeliveryWaveLines.RemoveRange(previous);
                var parts = request.ResolveSources && wave.WarehouseId.HasValue
                    ? resolved.Where(p => p.GroupId == wave.Id).Select(p => new DeliveryWaveLine { Id = Guid.NewGuid(), DeliveryWaveId = wave.Id,
                        ProductId = p.ProductId, Quantity = p.Quantity, SourceKey = p.SourceKey, SourceKind = p.SourceKind, SourceVersion = p.SourceVersion })
                    : edit.Lines.Select(l => new DeliveryWaveLine { Id = Guid.NewGuid(), DeliveryWaveId = wave.Id, ProductId = l.ProductId,
                        Quantity = l.Quantity, SourceKey = l.SourceKey, SourceKind = l.SourceKind });
                db.DeliveryWaveLines.AddRange(parts);
            }
            await db.SaveChangesAsync(token);
            await ValidatePlanAsync(plan, order, token);
            await UpdateCustomerImpact(plan, token);
            plan.IsManuallyAdjusted = true; plan.ShortageState = plan.ShortageDisposition == "RequestExtension" ? "ExtensionRequested" : "Open";
            ResetReview(plan, request.Note?.Trim());
            var waveIds = edits.Select(e => e.Wave.Id).ToArray();
            StartHold(plan, await db.DeliveryWaveLines.AnyAsync(l => waveIds.Contains(l.DeliveryWaveId) && l.SourceKey != null, token), restart: true);
            plan.ImpactReason = plan.RequiresReconfirmation ? "Cam kết giao thay đổi; cần retailer xác nhận lại sau khi duyệt."
                : plan.ConfirmedAt.HasValue ? "Thay đổi nội bộ; giữ nguyên xác nhận của retailer, chờ nhân viên duyệt." : "Admin/Operator đã điều chỉnh phương án giao.";
            await AddPlanningNotifications(plan, order, plan.RequiresReconfirmation, token);
            AddOperationAudit(plan, actor, "ManuallyAdjusted", request, before);
            await db.SaveChangesAsync(token);
        }, ct);
        return await GetAsync(orderId, actor, role, ct);
    }

    private void AddOperationAudit(DeliveryPlan plan, Guid? actor, string action, object values, object? before = null) => db.AuditLogRecords.Add(new() {
        Id = Guid.NewGuid(), EntityName = "DeliveryPlan", EntityId = plan.Id, UserAccountId = actor,
        Action = action, OldValues = before is null ? null : JsonSerializer.Serialize(before), NewValues = JsonSerializer.Serialize(values), Reason = plan.ImpactReason, CreatedAt = clock.GetUtcNow() });

    private static void ValidateForecast(ProductionDeliverySupply[] forecast)
    {
        if (forecast.Any(x => x.Id == Guid.Empty || x.ProductId == Guid.Empty || x.DestinationWarehouseId == Guid.Empty || x.Quantity < 0) ||
            forecast.Select(x => x.Id).Distinct().Count() != forecast.Length)
            throw FSCM.Application.Features.Picking.PickingOperationException.BadGateway("Nguồn sản xuất có mã trùng hoặc số lượng không hợp lệ.");
    }
}
