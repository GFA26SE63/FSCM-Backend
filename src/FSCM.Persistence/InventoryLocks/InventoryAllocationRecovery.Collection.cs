using System.Data;
using System.Text.Json;
using FSCM.Application.Features.InventoryLocks;
using FSCM.Application.Features.Orders;
using FSCM.Application.Features.Refunds;
using FSCM.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace FSCM.Persistence.InventoryLocks;

public sealed partial class InventoryAllocationRecovery
{
    /// <summary>A link issued against the original invoice can be paid after a cheaper replacement.</summary>
    public async Task SettleCollectedSurplusAsync(Guid orderId, CancellationToken ct)
    {
        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            var events = await db.AuditLogRecords.AsNoTracking().Where(row => row.EntityId == orderId && row.Action == Recovered)
                .OrderBy(row => row.CreatedAt).ToArrayAsync(ct);
            foreach (var entry in events)
            {
                var original = JsonSerializer.Deserialize<AllocationRecoveryResult>(entry.NewValues!)!;
                var report = (await HistoryAsync(original.LockId, ct)).Single(row => row.Id == original.Id);
                var remainingReduction = report.PreviousAmount - report.ChargedAmount - report.RefundAmount;
                if (report.Outcome != "Replaced" || remainingReduction <= 0) continue;
                var payment = await db.PaymentRecords.SingleAsync(row => row.SalesOrderId == orderId, ct);
                var covered = await db.ManualRefundRecords.Where(row => row.SalesOrderId == orderId &&
                    (row.Status == RefundStatuses.Refunded || RefundStatuses.Open.Contains(row.Status)))
                    .SumAsync(row => (decimal?)row.Amount, ct) ?? 0;
                var amount = Math.Min(remainingReduction, Math.Max(0, payment.ConfirmedAmount - payment.AdjustedAmount - covered));
                if (amount <= 0) continue;
                var actor = entry.UserAccountId
                    ?? throw InventoryLockOperationException.Conflict("Thiếu người khởi tạo xử lý phân bổ lại.");
                var role = await db.UserAccountRecords.Where(row => row.Id == actor).Select(row => row.Role).SingleAsync(ct);
                var recipient = await db.SalesOrderRecords.Where(row => row.Id == orderId)
                    .Select(row => row.RetailerNameSnapshot).SingleAsync(ct);
                var refund = await refunds.CreateAsync(new(orderId, amount, recipient,
                    $"Tự động hoàn phần thu dư sau phân bổ lại {report.Id:N}; theo yêu cầu xử lý khóa lô của người khởi tạo."),
                    $"allocation-late-refund:{report.Id:N}", actor, role, ct);
                var updated = report with { RefundId = refund.Id, RefundAmount = report.RefundAmount + amount,
                    DebtReduction = Math.Max(0, report.DebtReduction - amount) };
                db.AuditLogRecords.Add(new AuditLog { Id = Guid.NewGuid(), EntityName = nameof(SalesOrder), EntityId = orderId,
                    Action = CollectionRefunded, Reason = entry.Reason, CreatedAt = clock.GetUtcNow(),
                    NewValues = JsonSerializer.Serialize(updated) });
                await db.SaveChangesAsync(ct);
                await notifications.PublishRetailerAsync(orderId, "AllocationRefundCreated", "Đã lập phiếu hoàn tiền",
                    $"Đơn {report.OrderCode} đã nhận tiền sau khi thay lô. Phần thu dư {amount:0} VND đã được lập phiếu hoàn, chờ xử lý và xác minh.",
                    refund.Id, null, ct);
            }
            await transaction.CommitAsync(ct);
        });
        db.ChangeTracker.Clear();
    }
}
