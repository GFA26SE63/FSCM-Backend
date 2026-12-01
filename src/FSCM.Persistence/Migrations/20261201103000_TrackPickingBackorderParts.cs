using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FSCM.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class TrackPickingBackorderParts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_SHIPMENT_SalesOrderId_WarehouseId",
                table: "SHIPMENT");

            migrationBuilder.DropIndex(
                name: "IX_PICKING_LIST_PurchaseOrderId_WarehouseId",
                table: "PICKING_LIST");

            migrationBuilder.AddColumn<int>(
                name: "BackorderPart",
                table: "SHIPMENT",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "BackorderPart",
                table: "PICKING_LIST",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateIndex(
                name: "IX_SHIPMENT_SalesOrderId_WarehouseId_BackorderPart",
                table: "SHIPMENT",
                columns: new[] { "SalesOrderId", "WarehouseId", "BackorderPart" },
                unique: true,
                filter: "\"ReplacementCaseId\" IS NULL AND \"RetryOfShipmentId\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_PICKING_LIST_PurchaseOrderId_WarehouseId_BackorderPart",
                table: "PICKING_LIST",
                columns: new[] { "PurchaseOrderId", "WarehouseId", "BackorderPart" },
                unique: true);

            migrationBuilder.Sql("""
                INSERT INTO "SYS_SCREEN_API_MAPPING" ("BusinessRole","ApiCode","ScreenCode")
                SELECT profile, operation, screen
                FROM unnest(ARRAY['Admin','Operator','WarehouseKeeper','SalesManager','Sales','Retailer']) AS profile
                CROSS JOIN (VALUES
                    ('api:WarehouseDocuments.SplitPickingBackorder','readiness'),
                    ('api:WarehouseDocuments.SplitPickingBackorder','warehouse-outbound'),
                    ('api:WarehouseDocuments.ProposeBackorderStop','readiness'),
                    ('api:WarehouseDocuments.ProposeBackorderStop','warehouse-outbound')
                ) AS permissions(operation, screen)
                ON CONFLICT ("BusinessRole","ApiCode","ScreenCode") DO NOTHING;

                INSERT INTO "SYS_SCREEN_API_MAPPING" ("BusinessRole","ApiCode","ScreenCode")
                VALUES ('Retailer','api:WarehouseDocuments.ListBackorderStops','mobile-rt-orders'),
                       ('Retailer','api:WarehouseDocuments.DecideBackorderStop','mobile-rt-orders')
                ON CONFLICT ("BusinessRole","ApiCode","ScreenCode") DO NOTHING;

                INSERT INTO "SYS_ROLE_PERMISSION" ("Id","RoleId","PermissionKey","CreatedAt")
                SELECT gen_random_uuid(), role."Id", operation, now()
                FROM "SYS_ROLE" role
                JOIN (VALUES
                    ('Admin','api:WarehouseDocuments.SplitPickingBackorder'),
                    ('Admin','api:WarehouseDocuments.ProposeBackorderStop'),
                    ('Operator','api:WarehouseDocuments.SplitPickingBackorder'),
                    ('Operator','api:WarehouseDocuments.ProposeBackorderStop'),
                    ('Retailer','api:WarehouseDocuments.ListBackorderStops'),
                    ('Retailer','api:WarehouseDocuments.DecideBackorderStop')
                ) AS permissions(profile, operation) ON role."Code" = profile
                WHERE role."IsSystem"
                ON CONFLICT ("RoleId","PermissionKey") DO NOTHING;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DELETE FROM "SYS_SCREEN_API_MAPPING" WHERE "ApiCode" IN (
                    'api:WarehouseDocuments.SplitPickingBackorder','api:WarehouseDocuments.ProposeBackorderStop',
                    'api:WarehouseDocuments.ListBackorderStops','api:WarehouseDocuments.DecideBackorderStop');
                DELETE FROM "SYS_ROLE_PERMISSION" WHERE "PermissionKey" IN (
                    'api:WarehouseDocuments.SplitPickingBackorder','api:WarehouseDocuments.ProposeBackorderStop',
                    'api:WarehouseDocuments.ListBackorderStops','api:WarehouseDocuments.DecideBackorderStop');
                """);
            migrationBuilder.DropIndex(
                name: "IX_SHIPMENT_SalesOrderId_WarehouseId_BackorderPart",
                table: "SHIPMENT");

            migrationBuilder.DropIndex(
                name: "IX_PICKING_LIST_PurchaseOrderId_WarehouseId_BackorderPart",
                table: "PICKING_LIST");

            migrationBuilder.DropColumn(
                name: "BackorderPart",
                table: "SHIPMENT");

            migrationBuilder.DropColumn(
                name: "BackorderPart",
                table: "PICKING_LIST");

            migrationBuilder.CreateIndex(
                name: "IX_SHIPMENT_SalesOrderId_WarehouseId",
                table: "SHIPMENT",
                columns: new[] { "SalesOrderId", "WarehouseId" },
                unique: true,
                filter: "\"ReplacementCaseId\" IS NULL AND \"RetryOfShipmentId\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_PICKING_LIST_PurchaseOrderId_WarehouseId",
                table: "PICKING_LIST",
                columns: new[] { "PurchaseOrderId", "WarehouseId" },
                unique: true);
        }
    }
}
