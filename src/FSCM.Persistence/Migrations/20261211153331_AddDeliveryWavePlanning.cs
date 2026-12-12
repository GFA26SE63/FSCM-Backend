using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FSCM.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddDeliveryWavePlanning : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
INSERT INTO "SYS_SCREEN_API_MAPPING" ("BusinessRole","ApiCode","ScreenCode")
SELECT profile,operation,screen
FROM unnest(ARRAY['Admin','Operator','SalesManager','Sales','Retailer']) profile
CROSS JOIN unnest(ARRAY['api:DeliveryPlans.Get']) operation
CROSS JOIN unnest(ARRAY['orders','mobile-rt-orders','mobile-sales-orders']) screen
ON CONFLICT DO NOTHING;
INSERT INTO "SYS_SCREEN_API_MAPPING" ("BusinessRole","ApiCode","ScreenCode")
SELECT profile,operation,'orders'
FROM unnest(ARRAY['Admin','Operator']) profile
CROSS JOIN unnest(ARRAY['api:DeliveryPlans.Propose','api:DeliveryPlans.Update','api:DeliveryPlans.Approve','api:DeliveryPlans.Prepare','api:DeliveryPlans.ApproveQuote']) operation
ON CONFLICT DO NOTHING;
INSERT INTO "SYS_SCREEN_API_MAPPING" ("BusinessRole","ApiCode","ScreenCode") VALUES
('Retailer','api:DeliveryPlans.Confirm','orders'),('Retailer','api:DeliveryPlans.Confirm','mobile-rt-orders')
ON CONFLICT DO NOTHING;
INSERT INTO "SYS_ROLE_PERMISSION" ("Id","RoleId","PermissionKey","CreatedAt")
SELECT gen_random_uuid(),r."Id",m."ApiCode",now()
FROM "SYS_ROLE" r JOIN "SYS_SCREEN_API_MAPPING" m ON m."BusinessRole"=r."BaseRole"
WHERE m."ApiCode" LIKE 'api:DeliveryPlans.%'
 AND EXISTS (SELECT 1 FROM "SYS_ROLE_PERMISSION" p WHERE p."RoleId"=r."Id" AND p."PermissionKey"=m."ScreenCode")
 AND NOT EXISTS (SELECT 1 FROM "SYS_ROLE_PERMISSION" p WHERE p."RoleId"=r."Id" AND p."PermissionKey"=m."ApiCode")
GROUP BY r."Id",m."ApiCode";
""");
            migrationBuilder.AddColumn<Guid>(
                name: "DeliveryWaveId",
                table: "SALES_ORDER",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "FulfillmentWarehouseId",
                table: "SALES_ORDER",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsDemandOrder",
                table: "SALES_ORDER",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "ParentSalesOrderId",
                table: "SALES_ORDER",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "DELIVERY_PLAN",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SalesOrderId = table.Column<Guid>(type: "uuid", nullable: false),
                    Status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    Version = table.Column<int>(type: "integer", nullable: false),
                    ApprovedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    ApprovedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ConfirmedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    ConfirmedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Note = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DELIVERY_PLAN", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DELIVERY_PLAN_SALES_ORDER_SalesOrderId",
                        column: x => x.SalesOrderId,
                        principalTable: "SALES_ORDER",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_DELIVERY_PLAN_USER_ACCOUNT_ApprovedByUserId",
                        column: x => x.ApprovedByUserId,
                        principalTable: "USER_ACCOUNT",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_DELIVERY_PLAN_USER_ACCOUNT_ConfirmedByUserId",
                        column: x => x.ConfirmedByUserId,
                        principalTable: "USER_ACCOUNT",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "DELIVERY_WAVE",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    DeliveryPlanId = table.Column<Guid>(type: "uuid", nullable: false),
                    Sequence = table.Column<int>(type: "integer", nullable: false),
                    WarehouseId = table.Column<Guid>(type: "uuid", nullable: true),
                    DeliveryDate = table.Column<DateOnly>(type: "date", nullable: true),
                    Status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    ExecutionOrderId = table.Column<Guid>(type: "uuid", nullable: true),
                    Version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DELIVERY_WAVE", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DELIVERY_WAVE_DELIVERY_PLAN_DeliveryPlanId",
                        column: x => x.DeliveryPlanId,
                        principalTable: "DELIVERY_PLAN",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_DELIVERY_WAVE_SALES_ORDER_ExecutionOrderId",
                        column: x => x.ExecutionOrderId,
                        principalTable: "SALES_ORDER",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_DELIVERY_WAVE_WAREHOUSE_WarehouseId",
                        column: x => x.WarehouseId,
                        principalTable: "WAREHOUSE",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "DELIVERY_WAVE_LINE",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    DeliveryWaveId = table.Column<Guid>(type: "uuid", nullable: false),
                    ProductId = table.Column<Guid>(type: "uuid", nullable: false),
                    Quantity = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    SourceKey = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    SourceKind = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DELIVERY_WAVE_LINE", x => x.Id);
                    table.CheckConstraint("CK_DELIVERY_WAVE_LINE_Quantity", "\"Quantity\" > 0");
                    table.ForeignKey(
                        name: "FK_DELIVERY_WAVE_LINE_DELIVERY_WAVE_DeliveryWaveId",
                        column: x => x.DeliveryWaveId,
                        principalTable: "DELIVERY_WAVE",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_DELIVERY_WAVE_LINE_PRODUCT_ProductId",
                        column: x => x.ProductId,
                        principalTable: "PRODUCT",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SALES_ORDER_DeliveryWaveId",
                table: "SALES_ORDER",
                column: "DeliveryWaveId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SALES_ORDER_FulfillmentWarehouseId",
                table: "SALES_ORDER",
                column: "FulfillmentWarehouseId");

            migrationBuilder.CreateIndex(
                name: "IX_SALES_ORDER_ParentSalesOrderId",
                table: "SALES_ORDER",
                column: "ParentSalesOrderId");

            migrationBuilder.CreateIndex(
                name: "IX_DELIVERY_PLAN_ApprovedByUserId",
                table: "DELIVERY_PLAN",
                column: "ApprovedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_DELIVERY_PLAN_ConfirmedByUserId",
                table: "DELIVERY_PLAN",
                column: "ConfirmedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_DELIVERY_PLAN_SalesOrderId",
                table: "DELIVERY_PLAN",
                column: "SalesOrderId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_DELIVERY_WAVE_DeliveryPlanId_Sequence",
                table: "DELIVERY_WAVE",
                columns: new[] { "DeliveryPlanId", "Sequence" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_DELIVERY_WAVE_ExecutionOrderId",
                table: "DELIVERY_WAVE",
                column: "ExecutionOrderId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_DELIVERY_WAVE_WarehouseId",
                table: "DELIVERY_WAVE",
                column: "WarehouseId");

            migrationBuilder.CreateIndex(
                name: "IX_DELIVERY_WAVE_LINE_DeliveryWaveId",
                table: "DELIVERY_WAVE_LINE",
                column: "DeliveryWaveId");

            migrationBuilder.CreateIndex(
                name: "IX_DELIVERY_WAVE_LINE_ProductId",
                table: "DELIVERY_WAVE_LINE",
                column: "ProductId");

            migrationBuilder.CreateIndex(
                name: "IX_DELIVERY_WAVE_LINE_SourceKey",
                table: "DELIVERY_WAVE_LINE",
                column: "SourceKey");

            migrationBuilder.AddForeignKey(
                name: "FK_SALES_ORDER_SALES_ORDER_ParentSalesOrderId",
                table: "SALES_ORDER",
                column: "ParentSalesOrderId",
                principalTable: "SALES_ORDER",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_SALES_ORDER_WAREHOUSE_FulfillmentWarehouseId",
                table: "SALES_ORDER",
                column: "FulfillmentWarehouseId",
                principalTable: "WAREHOUSE",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_SALES_ORDER_SALES_ORDER_ParentSalesOrderId",
                table: "SALES_ORDER");

            migrationBuilder.DropForeignKey(
                name: "FK_SALES_ORDER_WAREHOUSE_FulfillmentWarehouseId",
                table: "SALES_ORDER");

            migrationBuilder.DropTable(
                name: "DELIVERY_WAVE_LINE");

            migrationBuilder.DropTable(
                name: "DELIVERY_WAVE");

            migrationBuilder.DropTable(
                name: "DELIVERY_PLAN");

            migrationBuilder.DropIndex(
                name: "IX_SALES_ORDER_DeliveryWaveId",
                table: "SALES_ORDER");

            migrationBuilder.DropIndex(
                name: "IX_SALES_ORDER_FulfillmentWarehouseId",
                table: "SALES_ORDER");

            migrationBuilder.DropIndex(
                name: "IX_SALES_ORDER_ParentSalesOrderId",
                table: "SALES_ORDER");

            migrationBuilder.DropColumn(
                name: "DeliveryWaveId",
                table: "SALES_ORDER");

            migrationBuilder.DropColumn(
                name: "FulfillmentWarehouseId",
                table: "SALES_ORDER");

            migrationBuilder.DropColumn(
                name: "IsDemandOrder",
                table: "SALES_ORDER");

            migrationBuilder.DropColumn(
                name: "ParentSalesOrderId",
                table: "SALES_ORDER");
        }
    }
}
