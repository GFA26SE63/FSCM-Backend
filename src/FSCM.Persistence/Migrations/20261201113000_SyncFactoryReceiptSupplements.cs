using FSCM.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace FSCM.Persistence.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261201113000_SyncFactoryReceiptSupplements")]
public sealed class SyncFactoryReceiptSupplements : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "FACTORY_RECEIPT_SUPPLEMENT_SYNC",
            columns: table => new
            {
                ReceiptDocumentId = table.Column<Guid>(type: "uuid", nullable: false),
                ReceiptCode = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                OriginalReceiptDocumentId = table.Column<Guid>(type: "uuid", nullable: false),
                OriginalPalletId = table.Column<Guid>(type: "uuid", nullable: false),
                ReceivedPalletId = table.Column<Guid>(type: "uuid", nullable: false),
                WarehouseId = table.Column<Guid>(type: "uuid", nullable: false),
                CoveredCartonCodes = table.Column<string[]>(type: "text[]", nullable: false),
                ReceivedCartonCodes = table.Column<string[]>(type: "text[]", nullable: false),
                ReceivedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                SyncedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                NextAttemptAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                Attempts = table.Column<int>(type: "integer", nullable: false),
                LastError = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
            },
            constraints: table => table.PrimaryKey("PK_FACTORY_RECEIPT_SUPPLEMENT_SYNC", row => row.ReceiptDocumentId));

        migrationBuilder.CreateIndex(
            name: "IX_FACTORY_RECEIPT_SUPPLEMENT_SYNC_OriginalReceiptDocumentId",
            table: "FACTORY_RECEIPT_SUPPLEMENT_SYNC",
            column: "OriginalReceiptDocumentId");
        migrationBuilder.CreateIndex(
            name: "IX_FACTORY_RECEIPT_SUPPLEMENT_SYNC_SyncedAt_NextAttemptAt",
            table: "FACTORY_RECEIPT_SUPPLEMENT_SYNC",
            columns: new[] { "SyncedAt", "NextAttemptAt" });

        migrationBuilder.Sql("""
            WITH supplement_audit AS MATERIALIZED (
                SELECT "EntityId", "NewValues"
                FROM "AUDIT_LOG"
                WHERE "Action" = 'FactorySupplementReceived' AND "EntityName" = 'WarehouseDocument'
            )
            INSERT INTO "FACTORY_RECEIPT_SUPPLEMENT_SYNC" (
                "ReceiptDocumentId", "ReceiptCode", "OriginalReceiptDocumentId", "OriginalPalletId",
                "ReceivedPalletId", "WarehouseId", "CoveredCartonCodes", "ReceivedCartonCodes", "ReceivedAt", "Attempts")
            SELECT receipt."Id", receipt."Code", original."Id", original_pallet."Id", received_pallet."Id",
                original."WarehouseId",
                ARRAY(SELECT jsonb_array_elements_text(audit."NewValues"->'CoveredCodes')),
                ARRAY(SELECT jsonb_array_elements_text(audit."NewValues"->'ReceivedCodes')),
                receipt."PostedAt", 0
            FROM supplement_audit audit
            JOIN "WAREHOUSE_DOCUMENT" original ON original."Id" = audit."EntityId"
            JOIN "WAREHOUSE_DOCUMENT" receipt ON receipt."Id" = (audit."NewValues"->>'ReceiptId')::uuid
            JOIN "FACTORY_PALLET" original_pallet ON original_pallet."Code" = audit."NewValues"->>'OriginalPalletCode'
            JOIN "FACTORY_PALLET" received_pallet ON received_pallet."Code" = audit."NewValues"->>'PalletCode'
            WHERE receipt."Status" = 'Posted'
                AND receipt."PostedAt" IS NOT NULL
            ON CONFLICT ("ReceiptDocumentId") DO NOTHING;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropTable("FACTORY_RECEIPT_SUPPLEMENT_SYNC");
}
