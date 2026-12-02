using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FSCM.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddWarehousePalletPicking : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ScanMethod",
                table: "WAREHOUSE_DOCUMENT_CARTON",
                type: "character varying(30)",
                maxLength: 30,
                nullable: false,
                defaultValue: "Carton");

            migrationBuilder.AddColumn<Guid>(
                name: "SourcePalletId",
                table: "WAREHOUSE_DOCUMENT_CARTON",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "CurrentPalletId",
                table: "BATCH_QR_LABEL",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "WAREHOUSE_PALLET",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    WarehouseId = table.Column<Guid>(type: "uuid", nullable: false),
                    Code = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Version = table.Column<int>(type: "integer", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WAREHOUSE_PALLET", x => x.Id);
                    table.ForeignKey(
                        name: "FK_WAREHOUSE_PALLET_WAREHOUSE_WarehouseId",
                        column: x => x.WarehouseId,
                        principalTable: "WAREHOUSE",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_WAREHOUSE_DOCUMENT_CARTON_SourcePalletId",
                table: "WAREHOUSE_DOCUMENT_CARTON",
                column: "SourcePalletId");

            migrationBuilder.CreateIndex(
                name: "IX_BATCH_QR_LABEL_CurrentPalletId",
                table: "BATCH_QR_LABEL",
                column: "CurrentPalletId");

            migrationBuilder.CreateIndex(
                name: "IX_WAREHOUSE_PALLET_WarehouseId_Code",
                table: "WAREHOUSE_PALLET",
                columns: new[] { "WarehouseId", "Code" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_BATCH_QR_LABEL_WAREHOUSE_PALLET_CurrentPalletId",
                table: "BATCH_QR_LABEL",
                column: "CurrentPalletId",
                principalTable: "WAREHOUSE_PALLET",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
            migrationBuilder.Sql("""
                INSERT INTO "WAREHOUSE_PALLET" ("Id", "WarehouseId", "Code", "Version", "CreatedAt")
                SELECT gen_random_uuid(), l."CurrentWarehouseId", p."Code", 1, min(l."GeneratedAt")
                FROM "BATCH_QR_LABEL" l
                JOIN "FACTORY_CARTON" c ON c."Code" = l."QrCode"
                JOIN "FACTORY_PALLET" p ON p."Id" = c."PalletId"
                WHERE l."Status" = 'Available' AND l."Quantity" = 1
                GROUP BY l."CurrentWarehouseId", p."Code"
                ON CONFLICT ("WarehouseId", "Code") DO NOTHING;

                UPDATE "BATCH_QR_LABEL" l SET "CurrentPalletId" = w."Id"
                FROM "FACTORY_CARTON" c
                JOIN "FACTORY_PALLET" p ON p."Id" = c."PalletId"
                JOIN "WAREHOUSE_PALLET" w ON w."Code" = p."Code"
                WHERE c."Code" = l."QrCode" AND w."WarehouseId" = l."CurrentWarehouseId"
                  AND l."Status" = 'Available' AND l."Quantity" = 1 AND l."CurrentPalletId" IS NULL;

                INSERT INTO "SYS_SCREEN_API_MAPPING" ("BusinessRole", "ApiCode", "ScreenCode")
                SELECT r.role, a.api, s.screen FROM
                  (VALUES ('Admin'), ('WarehouseKeeper'), ('Operator'), ('SalesManager'), ('Sales'), ('Retailer')) AS r(role)
                CROSS JOIN (VALUES ('api:WarehousePallets.List'), ('api:WarehousePallets.Detail'),
                  ('api:WarehousePallets.Create'), ('api:WarehousePallets.Move'),
                  ('api:WarehousePallets.Qr'), ('api:WarehousePallets.Label')) AS a(api)
                CROSS JOIN (VALUES ('warehouse-trace'), ('mobile-wk-operations')) AS s(screen)
                ON CONFLICT DO NOTHING;

                INSERT INTO "SYS_SCREEN_API_MAPPING" ("BusinessRole", "ApiCode", "ScreenCode")
                SELECT r.role, a.api, s.screen FROM
                  (VALUES ('Admin'), ('WarehouseKeeper'), ('Operator'), ('SalesManager'), ('Sales'), ('Retailer')) AS r(role)
                CROSS JOIN (VALUES ('api:WarehouseDocuments.PickingPallet'), ('api:WarehouseDocuments.PickPallet')) AS a(api)
                CROSS JOIN (VALUES ('warehouse-outbound'), ('warehouse-transfers'),
                  ('mobile-wk-picking'), ('mobile-wk-operations')) AS s(screen)
                ON CONFLICT DO NOTHING;

                INSERT INTO "SYS_ROLE_PERMISSION" ("Id", "RoleId", "PermissionKey", "CreatedAt")
                SELECT gen_random_uuid(), g.role_id, g.api, now() FROM (
                  SELECT DISTINCT r."Id" AS role_id, m."ApiCode" AS api
                  FROM "SYS_ROLE" r
                  JOIN "SYS_SCREEN_API_MAPPING" m ON m."BusinessRole" = r."BaseRole"
                  JOIN "SYS_ROLE_PERMISSION" s ON s."RoleId" = r."Id" AND s."PermissionKey" = m."ScreenCode"
                  WHERE m."ApiCode" LIKE 'api:WarehousePallets.%'
                     OR m."ApiCode" IN ('api:WarehouseDocuments.PickingPallet', 'api:WarehouseDocuments.PickPallet')
                ) g ON CONFLICT ("RoleId", "PermissionKey") DO NOTHING;
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_WAREHOUSE_DOCUMENT_CARTON_WAREHOUSE_PALLET_SourcePalletId",
                table: "WAREHOUSE_DOCUMENT_CARTON",
                column: "SourcePalletId",
                principalTable: "WAREHOUSE_PALLET",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DELETE FROM "SYS_ROLE_PERMISSION" WHERE "PermissionKey" LIKE 'api:WarehousePallets.%'
                  OR "PermissionKey" IN ('api:WarehouseDocuments.PickingPallet', 'api:WarehouseDocuments.PickPallet');
                DELETE FROM "SYS_SCREEN_API_MAPPING" WHERE "ApiCode" LIKE 'api:WarehousePallets.%'
                  OR "ApiCode" IN ('api:WarehouseDocuments.PickingPallet', 'api:WarehouseDocuments.PickPallet');
                """);
            migrationBuilder.DropForeignKey(
                name: "FK_BATCH_QR_LABEL_WAREHOUSE_PALLET_CurrentPalletId",
                table: "BATCH_QR_LABEL");

            migrationBuilder.DropForeignKey(
                name: "FK_WAREHOUSE_DOCUMENT_CARTON_WAREHOUSE_PALLET_SourcePalletId",
                table: "WAREHOUSE_DOCUMENT_CARTON");

            migrationBuilder.DropTable(
                name: "WAREHOUSE_PALLET");

            migrationBuilder.DropIndex(
                name: "IX_WAREHOUSE_DOCUMENT_CARTON_SourcePalletId",
                table: "WAREHOUSE_DOCUMENT_CARTON");

            migrationBuilder.DropIndex(
                name: "IX_BATCH_QR_LABEL_CurrentPalletId",
                table: "BATCH_QR_LABEL");

            migrationBuilder.DropColumn(
                name: "ScanMethod",
                table: "WAREHOUSE_DOCUMENT_CARTON");

            migrationBuilder.DropColumn(
                name: "SourcePalletId",
                table: "WAREHOUSE_DOCUMENT_CARTON");

            migrationBuilder.DropColumn(
                name: "CurrentPalletId",
                table: "BATCH_QR_LABEL");
        }
    }
}
