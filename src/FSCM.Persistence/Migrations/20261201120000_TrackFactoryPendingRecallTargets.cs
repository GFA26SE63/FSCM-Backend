using FSCM.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace FSCM.Persistence.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261201120000_TrackFactoryPendingRecallTargets")]
public sealed class TrackFactoryPendingRecallTargets : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        foreach (var column in new[] { "BatchId", "LabelId", "WarehouseId" })
            migrationBuilder.AlterColumn<Guid>(column, "PRODUCTION_RECALL_TARGET", "uuid",
                nullable: true, oldClrType: typeof(Guid), oldType: "uuid");

        migrationBuilder.CreateIndex(
            name: "IX_PRODUCTION_RECALL_TARGET_CaseId_QrCode",
            table: "PRODUCTION_RECALL_TARGET",
            columns: new[] { "CaseId", "QrCode" },
            unique: true,
            filter: "\"LabelId\" IS NULL");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Preserve traceability evidence: fail rollback while there are targets the older schema cannot represent.
        migrationBuilder.Sql("""
            DO $$
            BEGIN
                IF EXISTS (SELECT 1 FROM "PRODUCTION_RECALL_TARGET"
                           WHERE "LabelId" IS NULL OR "BatchId" IS NULL OR "WarehouseId" IS NULL) THEN
                    RAISE EXCEPTION 'Cannot roll back while factory-only recall targets exist.';
                END IF;
            END $$;
            """);
        migrationBuilder.DropIndex("IX_PRODUCTION_RECALL_TARGET_CaseId_QrCode", "PRODUCTION_RECALL_TARGET");
        foreach (var column in new[] { "BatchId", "LabelId", "WarehouseId" })
            migrationBuilder.AlterColumn<Guid>(column, "PRODUCTION_RECALL_TARGET", "uuid",
                nullable: false, oldClrType: typeof(Guid), oldType: "uuid", oldNullable: true);
    }
}
