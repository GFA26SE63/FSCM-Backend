using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FSCM.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class LinkReplacementShipments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                INSERT INTO "SYS_SCREEN_API_MAPPING" ("BusinessRole","ApiCode","ScreenCode")
                SELECT profile, 'api:WarehouseDocuments.IssueReplacement', screen
                FROM unnest(ARRAY['Admin','Operator','WarehouseKeeper','SalesManager','Sales','Retailer']) AS profile
                CROSS JOIN unnest(ARRAY['complaints','warehouse-outbound']) AS screen
                ON CONFLICT ("BusinessRole","ApiCode","ScreenCode") DO NOTHING;
                INSERT INTO "SYS_SCREEN_API_MAPPING" ("BusinessRole","ApiCode","ScreenCode")
                SELECT profile, 'api:WarehouseDocuments.ListReplacementIssues', 'warehouse-outbound'
                FROM unnest(ARRAY['Admin','Operator','WarehouseKeeper','SalesManager','Sales','Retailer']) AS profile
                ON CONFLICT ("BusinessRole","ApiCode","ScreenCode") DO NOTHING;
                INSERT INTO "SYS_ROLE_PERMISSION" ("Id","RoleId","PermissionKey","CreatedAt")
                SELECT gen_random_uuid(),r."Id",permission,now()
                FROM "SYS_ROLE" r CROSS JOIN unnest(ARRAY['api:WarehouseDocuments.IssueReplacement','api:WarehouseDocuments.ListReplacementIssues']) AS permission
                WHERE r."IsSystem" AND r."Code" IN ('Admin','WarehouseKeeper')
                ON CONFLICT ("RoleId","PermissionKey") DO NOTHING;
                """);
            migrationBuilder.DropIndex(
                name: "IX_SHIPMENT_SalesOrderId_WarehouseId",
                table: "SHIPMENT");

            migrationBuilder.AddColumn<Guid>(
                name: "ReplacementCaseId",
                table: "SHIPMENT",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_SHIPMENT_ReplacementCaseId",
                table: "SHIPMENT",
                column: "ReplacementCaseId");

            migrationBuilder.CreateIndex(
                name: "IX_SHIPMENT_SalesOrderId_WarehouseId",
                table: "SHIPMENT",
                columns: new[] { "SalesOrderId", "WarehouseId" },
                unique: true,
                filter: "\"ReplacementCaseId\" IS NULL");

            migrationBuilder.AddForeignKey(
                name: "FK_SHIPMENT_REPLACEMENT_CASE_ReplacementCaseId",
                table: "SHIPMENT",
                column: "ReplacementCaseId",
                principalTable: "REPLACEMENT_CASE",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DELETE FROM "SYS_SCREEN_API_MAPPING" WHERE "ApiCode" IN ('api:WarehouseDocuments.IssueReplacement','api:WarehouseDocuments.ListReplacementIssues');
                DELETE FROM "SYS_ROLE_PERMISSION" WHERE "PermissionKey" IN ('api:WarehouseDocuments.IssueReplacement','api:WarehouseDocuments.ListReplacementIssues');
                """);
            migrationBuilder.DropForeignKey(
                name: "FK_SHIPMENT_REPLACEMENT_CASE_ReplacementCaseId",
                table: "SHIPMENT");

            migrationBuilder.DropIndex(
                name: "IX_SHIPMENT_ReplacementCaseId",
                table: "SHIPMENT");

            migrationBuilder.DropIndex(
                name: "IX_SHIPMENT_SalesOrderId_WarehouseId",
                table: "SHIPMENT");

            migrationBuilder.DropColumn(
                name: "ReplacementCaseId",
                table: "SHIPMENT");

            migrationBuilder.CreateIndex(
                name: "IX_SHIPMENT_SalesOrderId_WarehouseId",
                table: "SHIPMENT",
                columns: new[] { "SalesOrderId", "WarehouseId" },
                unique: true);
        }
    }
}
