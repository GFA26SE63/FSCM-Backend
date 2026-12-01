using FSCM.Domain.Entities;
using FSCM.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore;

namespace FSCM.Persistence.WarehouseWork;

/// <summary>At-least-once delivery; the factory acknowledgement is idempotent by pallet/receipt.</summary>
public sealed class FactoryReceiptSyncDispatcher(AppDbContext db, FactoryTraceabilityService factory, TimeProvider clock)
{
    public async Task<int> DispatchAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var pending = await db.Set<FactoryReceiptSync>()
            .Where(x => x.SyncedAt == null && (x.NextAttemptAt == null || x.NextAttemptAt <= now))
            .OrderBy(x => x.NextAttemptAt ?? x.ReceivedAt).ThenBy(x => x.PalletId).Take(100).ToArrayAsync(ct);
        var synced = 0;
        foreach (var message in pending)
        {
            try
            {
                await factory.AcknowledgeReceiptAsync(message, ct);
                message.SyncedAt = clock.GetUtcNow();
                message.LastError = null;
                message.NextAttemptAt = null;
                synced++;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception e)
            {
                message.LastError = e.GetType().Name;
                message.NextAttemptAt = clock.GetUtcNow().AddMinutes(Math.Pow(2, Math.Min(message.Attempts, 8)));
            }
            message.Attempts++;
            await db.SaveChangesAsync(ct);
        }
        return synced;
    }
}
