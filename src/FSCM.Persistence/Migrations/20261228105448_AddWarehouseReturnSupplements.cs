using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FSCM.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddWarehouseReturnSupplements : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "WAREHOUSE_RETURN_SUPPLEMENT",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OriginalReceiptId = table.Column<Guid>(type: "uuid", nullable: false),
                    SupplementReceiptId = table.Column<Guid>(type: "uuid", nullable: false),
                    Number = table.Column<int>(type: "integer", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WAREHOUSE_RETURN_SUPPLEMENT", x => x.Id);
                    table.ForeignKey(
                        name: "FK_WAREHOUSE_RETURN_SUPPLEMENT_WAREHOUSE_RETURN_RECEIPT_Origin~",
                        column: x => x.OriginalReceiptId,
                        principalTable: "WAREHOUSE_RETURN_RECEIPT",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_WAREHOUSE_RETURN_SUPPLEMENT_WAREHOUSE_RETURN_RECEIPT_Supple~",
                        column: x => x.SupplementReceiptId,
                        principalTable: "WAREHOUSE_RETURN_RECEIPT",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_WAREHOUSE_RETURN_SUPPLEMENT_OriginalReceiptId_Number",
                table: "WAREHOUSE_RETURN_SUPPLEMENT",
                columns: new[] { "OriginalReceiptId", "Number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_WAREHOUSE_RETURN_SUPPLEMENT_SupplementReceiptId",
                table: "WAREHOUSE_RETURN_SUPPLEMENT",
                column: "SupplementReceiptId",
                unique: true);

            // Whoever can inspect returned goods can also open a supplement for them.
            migrationBuilder.Sql("""
                INSERT INTO "SYS_SCREEN_API_MAPPING" ("BusinessRole", "ApiCode", "ScreenCode")
                SELECT "BusinessRole", 'api:WarehouseDocuments.OpenReturnSupplement', "ScreenCode"
                FROM "SYS_SCREEN_API_MAPPING"
                WHERE "ApiCode" = 'api:WarehouseDocuments.InspectReturn'
                ON CONFLICT DO NOTHING;

                INSERT INTO "SYS_ROLE_PERMISSION" ("Id", "RoleId", "PermissionKey", "CreatedAt")
                SELECT gen_random_uuid(), "RoleId", 'api:WarehouseDocuments.OpenReturnSupplement', now()
                FROM "SYS_ROLE_PERMISSION"
                WHERE "PermissionKey" = 'api:WarehouseDocuments.InspectReturn'
                ON CONFLICT DO NOTHING;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DELETE FROM "SYS_ROLE_PERMISSION" WHERE "PermissionKey" = 'api:WarehouseDocuments.OpenReturnSupplement';
                DELETE FROM "SYS_SCREEN_API_MAPPING" WHERE "ApiCode" = 'api:WarehouseDocuments.OpenReturnSupplement';
                """);

            migrationBuilder.DropTable(
                name: "WAREHOUSE_RETURN_SUPPLEMENT");
        }
    }
}
