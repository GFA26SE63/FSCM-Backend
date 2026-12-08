using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FSCM.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPurchaseOrderBatchLifecycle : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_SALES_ORDER_Status",
                table: "SALES_ORDER");

            migrationBuilder.AlterColumn<Guid>(
                name: "SalesOrderQuoteId",
                table: "PURCHASE_ORDER",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ApprovedAt",
                table: "ALLOCATION_RUN",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ApprovedByUserId",
                table: "ALLOCATION_RUN",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "BatchCutoffAt",
                table: "ALLOCATION_RUN",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_SALES_ORDER_Status",
                table: "SALES_ORDER",
                sql: "\"Status\" BETWEEN 0 AND 16");

            migrationBuilder.CreateIndex(
                name: "IX_ALLOCATION_RUN_BatchCutoffAt",
                table: "ALLOCATION_RUN",
                column: "BatchCutoffAt");

            migrationBuilder.Sql("""
                INSERT INTO "SYS_SCREEN_API_MAPPING" ("BusinessRole", "ApiCode", "ScreenCode")
                SELECT profile, operation, 'allocation'
                FROM unnest(ARRAY['Admin','Operator']) AS profile
                CROSS JOIN unnest(ARRAY['api:PurchaseOrderBatches.List','api:PurchaseOrderBatches.Approve']) AS operation
                ON CONFLICT DO NOTHING;

                INSERT INTO "SYS_ROLE_PERMISSION" ("Id", "RoleId", "PermissionKey", "CreatedAt")
                SELECT gen_random_uuid(), role."Id", operation, now()
                FROM "SYS_ROLE" AS role
                CROSS JOIN unnest(ARRAY['api:PurchaseOrderBatches.List','api:PurchaseOrderBatches.Approve']) AS operation
                WHERE role."IsSystem" AND role."Code" IN ('Admin','Operator')
                  AND EXISTS (SELECT 1 FROM "SYS_ROLE_PERMISSION" AS screen
                      WHERE screen."RoleId" = role."Id" AND screen."PermissionKey" = 'allocation')
                ON CONFLICT DO NOTHING;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$
                BEGIN
                    IF EXISTS (SELECT 1 FROM "PURCHASE_ORDER" WHERE "SalesOrderQuoteId" IS NULL)
                       OR EXISTS (SELECT 1 FROM "ALLOCATION_RUN" WHERE "BatchCutoffAt" IS NOT NULL) THEN
                        RAISE EXCEPTION 'Resolve purchase order batches before reverting their schema.';
                    END IF;
                END $$;
                DELETE FROM "SYS_ROLE_PERMISSION" WHERE "PermissionKey" IN ('api:PurchaseOrderBatches.List','api:PurchaseOrderBatches.Approve');
                DELETE FROM "SYS_SCREEN_API_MAPPING" WHERE "ApiCode" IN ('api:PurchaseOrderBatches.List','api:PurchaseOrderBatches.Approve');
                """);
            migrationBuilder.DropCheckConstraint(
                name: "CK_SALES_ORDER_Status",
                table: "SALES_ORDER");

            migrationBuilder.DropIndex(
                name: "IX_ALLOCATION_RUN_BatchCutoffAt",
                table: "ALLOCATION_RUN");

            migrationBuilder.DropColumn(
                name: "ApprovedAt",
                table: "ALLOCATION_RUN");

            migrationBuilder.DropColumn(
                name: "ApprovedByUserId",
                table: "ALLOCATION_RUN");

            migrationBuilder.DropColumn(
                name: "BatchCutoffAt",
                table: "ALLOCATION_RUN");

            migrationBuilder.AlterColumn<Guid>(
                name: "SalesOrderQuoteId",
                table: "PURCHASE_ORDER",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_SALES_ORDER_Status",
                table: "SALES_ORDER",
                sql: "\"Status\" BETWEEN 0 AND 15");
        }
    }
}
