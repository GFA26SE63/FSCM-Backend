using FSCM.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore;

namespace FSCM.Persistence.WarehouseWork;

public interface IProductionSupplyVersion
{
    Task<string> ReadAsync(CancellationToken ct);
}

// A publication is immutable. Physical supply changes when the factory accepts a
// receipt or supplement. Read all three sources in the caller's database snapshot.
// Orders and inventory affect allocation locally, not the factory's published quantities.
public sealed class ProductionSupplyVersion(AppDbContext db) : IProductionSupplyVersion
{
    public Task<string> ReadAsync(CancellationToken ct) =>
        db.Database.SqlQueryRaw<string>("""
            SELECT encode(sha256(convert_to(concat_ws('|',
              coalesce((SELECT string_agg("Id"::text, ',' ORDER BY "Id")
                          FROM "PRODUCTION_PLAN" WHERE "Status" = 'Published'), ''),
              coalesce((SELECT string_agg(concat_ws(':', "PalletId", "ReceiptDocumentId", extract(epoch FROM "SyncedAt")), ',' ORDER BY "PalletId")
                          FROM "FACTORY_RECEIPT_SYNC" WHERE "SyncedAt" IS NOT NULL), ''),
              coalesce((SELECT string_agg(concat_ws(':', "ReceiptDocumentId", extract(epoch FROM "SyncedAt")), ',' ORDER BY "ReceiptDocumentId")
                          FROM "FACTORY_RECEIPT_SUPPLEMENT_SYNC" WHERE "SyncedAt" IS NOT NULL), '')
            ), 'UTF8')), 'hex') AS "Value"
            """).SingleAsync(ct);
}
