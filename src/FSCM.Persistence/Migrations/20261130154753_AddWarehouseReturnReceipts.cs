using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FSCM.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddWarehouseReturnReceipts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                INSERT INTO "SYS_SCREEN_API_MAPPING" ("BusinessRole","ApiCode","ScreenCode")
                SELECT profile, 'api:WarehouseDocuments.' || action, screen
                FROM unnest(ARRAY['Admin','Operator','WarehouseKeeper','SalesManager','Sales','Retailer']) AS profile
                CROSS JOIN (VALUES
                    ('ListReturns','warehouse-inbound'),('InspectReturn','warehouse-inbound'),('PostReturn','warehouse-inbound'),
                    ('DisposeReturn','warehouse-inbound'),('OpenReturn','warehouse-inbound'),('OpenReturn','readiness'),
                    ('OpenReturn','complaints'),('CollectReturn','complaints'),('CollectReturn','warehouse-inbound'),('CollectReturn','readiness'),
                    ('CloseUndeliveredReturn','warehouse-inbound'),('CloseUndeliveredReturn','readiness')
                ) AS operations(action, screen)
                ON CONFLICT ("BusinessRole","ApiCode","ScreenCode") DO NOTHING;
                INSERT INTO "SYS_ROLE_PERMISSION" ("Id","RoleId","PermissionKey","CreatedAt")
                SELECT gen_random_uuid(),r."Id",'api:WarehouseDocuments.' || action,now()
                FROM "SYS_ROLE" r CROSS JOIN (VALUES
                    ('Admin','ListReturns'),('Admin','InspectReturn'),('Admin','PostReturn'),('Admin','DisposeReturn'),
                    ('Admin','OpenReturn'),('Admin','CloseUndeliveredReturn'),('Operator','OpenReturn'),('Operator','CloseUndeliveredReturn'),
                    ('Admin','CollectReturn'),('Operator','CollectReturn'),
                    ('WarehouseKeeper','ListReturns'),('WarehouseKeeper','OpenReturn'),('WarehouseKeeper','InspectReturn'),('WarehouseKeeper','PostReturn')
                ) AS grants(role_code, action)
                WHERE r."IsSystem" AND r."Code"=role_code
                ON CONFLICT ("RoleId","PermissionKey") DO NOTHING;
                """);
            migrationBuilder.AddColumn<bool>(
                name: "WarehouseReceiptRequired",
                table: "RECEIPT_DISCREPANCY",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "WAREHOUSE_RETURN_RECEIPT",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceKind = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    SourceId = table.Column<Guid>(type: "uuid", nullable: false),
                    ShipmentId = table.Column<Guid>(type: "uuid", nullable: false),
                    WarehouseId = table.Column<Guid>(type: "uuid", nullable: false),
                    Code = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    Status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    ExpectedQuantity = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    ReceivedQuantity = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    CartonsJson = table.Column<string>(type: "jsonb", nullable: false),
                    Version = table.Column<int>(type: "integer", nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    PostedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    PostedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    SettlementAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    DebtOffsetAmount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    RefundAmount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    RefundId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WAREHOUSE_RETURN_RECEIPT", x => x.Id);
                    table.ForeignKey(
                        name: "FK_WAREHOUSE_RETURN_RECEIPT_SHIPMENT_ShipmentId",
                        column: x => x.ShipmentId,
                        principalTable: "SHIPMENT",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_WAREHOUSE_RETURN_RECEIPT_USER_ACCOUNT_CreatedByUserId",
                        column: x => x.CreatedByUserId,
                        principalTable: "USER_ACCOUNT",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_WAREHOUSE_RETURN_RECEIPT_USER_ACCOUNT_PostedByUserId",
                        column: x => x.PostedByUserId,
                        principalTable: "USER_ACCOUNT",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_WAREHOUSE_RETURN_RECEIPT_WAREHOUSE_WarehouseId",
                        column: x => x.WarehouseId,
                        principalTable: "WAREHOUSE",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_WAREHOUSE_RETURN_RECEIPT_CreatedByUserId",
                table: "WAREHOUSE_RETURN_RECEIPT",
                column: "CreatedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_WAREHOUSE_RETURN_RECEIPT_PostedByUserId",
                table: "WAREHOUSE_RETURN_RECEIPT",
                column: "PostedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_WAREHOUSE_RETURN_RECEIPT_ShipmentId",
                table: "WAREHOUSE_RETURN_RECEIPT",
                column: "ShipmentId");

            migrationBuilder.CreateIndex(
                name: "IX_WAREHOUSE_RETURN_RECEIPT_SourceKind_SourceId",
                table: "WAREHOUSE_RETURN_RECEIPT",
                columns: new[] { "SourceKind", "SourceId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_WAREHOUSE_RETURN_RECEIPT_WarehouseId_Status",
                table: "WAREHOUSE_RETURN_RECEIPT",
                columns: new[] { "WarehouseId", "Status" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DELETE FROM "SYS_SCREEN_API_MAPPING" WHERE "ApiCode" IN (
                    'api:WarehouseDocuments.ListReturns','api:WarehouseDocuments.OpenReturn','api:WarehouseDocuments.InspectReturn',
                    'api:WarehouseDocuments.PostReturn','api:WarehouseDocuments.DisposeReturn','api:WarehouseDocuments.CloseUndeliveredReturn','api:WarehouseDocuments.CollectReturn');
                DELETE FROM "SYS_ROLE_PERMISSION" WHERE "PermissionKey" IN (
                    'api:WarehouseDocuments.ListReturns','api:WarehouseDocuments.OpenReturn','api:WarehouseDocuments.InspectReturn',
                    'api:WarehouseDocuments.PostReturn','api:WarehouseDocuments.DisposeReturn','api:WarehouseDocuments.CloseUndeliveredReturn','api:WarehouseDocuments.CollectReturn');
                """);
            migrationBuilder.DropTable(
                name: "WAREHOUSE_RETURN_RECEIPT");

            migrationBuilder.DropColumn(
                name: "WarehouseReceiptRequired",
                table: "RECEIPT_DISCREPANCY");
        }
    }
}
