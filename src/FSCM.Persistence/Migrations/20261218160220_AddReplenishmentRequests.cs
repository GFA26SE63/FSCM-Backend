using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FSCM.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddReplenishmentRequests : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "REPLENISHMENT_REQUEST",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Code = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    ReplacementCaseId = table.Column<Guid>(type: "uuid", nullable: false),
                    WarehouseId = table.Column<Guid>(type: "uuid", nullable: false),
                    ProductId = table.Column<Guid>(type: "uuid", nullable: false),
                    Quantity = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    RequestedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    ReviewedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    ReviewedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ReviewNote = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    FactoryBatchCode = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_REPLENISHMENT_REQUEST", x => x.Id);
                    table.CheckConstraint("CK_REPLENISHMENT_REQUEST_Quantity", "\"Quantity\" > 0");
                    table.ForeignKey(
                        name: "FK_REPLENISHMENT_REQUEST_PRODUCT_ProductId",
                        column: x => x.ProductId,
                        principalTable: "PRODUCT",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_REPLENISHMENT_REQUEST_REPLACEMENT_CASE_ReplacementCaseId",
                        column: x => x.ReplacementCaseId,
                        principalTable: "REPLACEMENT_CASE",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_REPLENISHMENT_REQUEST_USER_ACCOUNT_RequestedByUserId",
                        column: x => x.RequestedByUserId,
                        principalTable: "USER_ACCOUNT",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_REPLENISHMENT_REQUEST_USER_ACCOUNT_ReviewedByUserId",
                        column: x => x.ReviewedByUserId,
                        principalTable: "USER_ACCOUNT",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_REPLENISHMENT_REQUEST_WAREHOUSE_WarehouseId",
                        column: x => x.WarehouseId,
                        principalTable: "WAREHOUSE",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_REPLENISHMENT_REQUEST_Code",
                table: "REPLENISHMENT_REQUEST",
                column: "Code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_REPLENISHMENT_REQUEST_ProductId",
                table: "REPLENISHMENT_REQUEST",
                column: "ProductId");

            migrationBuilder.CreateIndex(
                name: "IX_REPLENISHMENT_REQUEST_ReplacementCaseId",
                table: "REPLENISHMENT_REQUEST",
                column: "ReplacementCaseId",
                unique: true,
                filter: "\"Status\" NOT IN ('Rejected', 'Cancelled')");

            migrationBuilder.CreateIndex(
                name: "IX_REPLENISHMENT_REQUEST_RequestedByUserId",
                table: "REPLENISHMENT_REQUEST",
                column: "RequestedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_REPLENISHMENT_REQUEST_ReviewedByUserId",
                table: "REPLENISHMENT_REQUEST",
                column: "ReviewedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_REPLENISHMENT_REQUEST_WarehouseId",
                table: "REPLENISHMENT_REQUEST",
                column: "WarehouseId");

            // Seed quyền API cho DB đã có; chỉ cấp khóa API, không tự cấp thêm màn hình cho role.
            migrationBuilder.Sql("""
                INSERT INTO "SYS_SCREEN_API_MAPPING" ("BusinessRole", "ApiCode", "ScreenCode")
                SELECT role, 'api:ReplenishmentRequests.' || action, screen
                FROM (VALUES
                    ('Create','Admin','warehouse-outbound'), ('Create','Operator','warehouse-outbound'), ('Create','WarehouseKeeper','warehouse-outbound'),
                    ('List','Admin','complaints'), ('List','Operator','complaints'), ('List','SalesManager','complaints'), ('List','WarehouseKeeper','complaints'),
                    ('List','Admin','warehouse-outbound'), ('List','Operator','warehouse-outbound'), ('List','SalesManager','warehouse-outbound'), ('List','WarehouseKeeper','warehouse-outbound'),
                    ('Cancel','Admin','complaints'), ('Cancel','Operator','complaints'), ('Cancel','SalesManager','complaints'), ('Cancel','WarehouseKeeper','complaints'),
                    ('Cancel','Admin','warehouse-outbound'), ('Cancel','Operator','warehouse-outbound'), ('Cancel','SalesManager','warehouse-outbound'), ('Cancel','WarehouseKeeper','warehouse-outbound'),
                    ('Review','Admin','complaints'), ('Review','Operator','complaints'), ('Review','SalesManager','complaints'),
                    ('Review','Admin','warehouse-outbound'), ('Review','Operator','warehouse-outbound'), ('Review','SalesManager','warehouse-outbound')
                ) AS grants(action, role, screen)
                ON CONFLICT DO NOTHING;

                INSERT INTO "SYS_ROLE_PERMISSION" ("Id", "RoleId", "PermissionKey", "CreatedAt")
                SELECT gen_random_uuid(), r."Id", 'api:ReplenishmentRequests.' || grants.action, now()
                FROM "SYS_ROLE" r
                JOIN (VALUES
                    ('Create','Admin'), ('Create','Operator'), ('Create','WarehouseKeeper'),
                    ('List','Admin'), ('List','Operator'), ('List','SalesManager'), ('List','WarehouseKeeper'),
                    ('Cancel','Admin'), ('Cancel','Operator'), ('Cancel','SalesManager'), ('Cancel','WarehouseKeeper'),
                    ('Review','Admin'), ('Review','Operator'), ('Review','SalesManager')
                ) AS grants(action, role) ON grants.role = r."BaseRole"
                WHERE r."IsSystem" = TRUE
                ON CONFLICT DO NOTHING;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DELETE FROM "SYS_ROLE_PERMISSION" WHERE "PermissionKey" LIKE 'api:ReplenishmentRequests.%';
                DELETE FROM "SYS_SCREEN_API_MAPPING" WHERE "ApiCode" LIKE 'api:ReplenishmentRequests.%';
                """);

            migrationBuilder.DropTable(
                name: "REPLENISHMENT_REQUEST");
        }
    }
}
