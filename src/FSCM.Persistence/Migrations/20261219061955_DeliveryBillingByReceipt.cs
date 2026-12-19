using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FSCM.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class DeliveryBillingByReceipt : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Mirror only existing read grants and existing screen mappings.
            migrationBuilder.Sql("""
                INSERT INTO "SYS_SCREEN_API_MAPPING" ("BusinessRole", "ApiCode", "ScreenCode")
                SELECT m."BusinessRole", op, m."ScreenCode" FROM "SYS_SCREEN_API_MAPPING" m
                CROSS JOIN unnest(ARRAY['api:DeliveryPlans.Billing','api:DeliveryPlans.BillingStatuses']) op
                WHERE m."ApiCode" = 'api:DeliveryPlans.Get'
                ON CONFLICT DO NOTHING;
                INSERT INTO "SYS_ROLE_PERMISSION" ("Id", "RoleId", "PermissionKey", "CreatedAt")
                SELECT gen_random_uuid(), p."RoleId", op, now() FROM "SYS_ROLE_PERMISSION" p
                CROSS JOIN unnest(ARRAY['api:DeliveryPlans.Billing','api:DeliveryPlans.BillingStatuses']) op
                WHERE p."PermissionKey" = 'api:DeliveryPlans.Get'
                ON CONFLICT DO NOTHING;
                """);
            migrationBuilder.DropIndex(
                name: "IX_PICKING_LIST_PurchaseOrderId_WarehouseId_BackorderPart",
                table: "PICKING_LIST");

            migrationBuilder.AddColumn<Guid>(
                name: "ExecutionOrderId",
                table: "PICKING_LIST",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "BillingPricePartsJson",
                table: "ALLOCATION",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "BillingWaveLineId",
                table: "ALLOCATION",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "DELIVERY_BILLING_AGREEMENT",
                columns: table => new
                {
                    SalesOrderId = table.Column<Guid>(type: "uuid", nullable: false),
                    PurchaseOrderId = table.Column<Guid>(type: "uuid", nullable: true),
                    OfferedRevision = table.Column<int>(type: "integer", nullable: true),
                    AcceptedRevision = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DELIVERY_BILLING_AGREEMENT", x => x.SalesOrderId);
                    table.ForeignKey(
                        name: "FK_DELIVERY_BILLING_AGREEMENT_PURCHASE_ORDER_PurchaseOrderId",
                        column: x => x.PurchaseOrderId,
                        principalTable: "PURCHASE_ORDER",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_DELIVERY_BILLING_AGREEMENT_SALES_ORDER_SalesOrderId",
                        column: x => x.SalesOrderId,
                        principalTable: "SALES_ORDER",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "DELIVERY_BILLING_REVISION",
                columns: table => new
                {
                    SalesOrderId = table.Column<Guid>(type: "uuid", nullable: false),
                    Revision = table.Column<int>(type: "integer", nullable: false),
                    PricesJson = table.Column<string>(type: "jsonb", nullable: false),
                    OfferedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    AcceptedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    AcceptedBy = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DELIVERY_BILLING_REVISION", x => new { x.SalesOrderId, x.Revision });
                    table.ForeignKey(
                        name: "FK_DELIVERY_BILLING_REVISION_DELIVERY_BILLING_AGREEMENT_SalesO~",
                        column: x => x.SalesOrderId,
                        principalTable: "DELIVERY_BILLING_AGREEMENT",
                        principalColumn: "SalesOrderId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "DELIVERY_INVOICE",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    InvoiceCode = table.Column<string>(type: "text", nullable: false),
                    SalesOrderId = table.Column<Guid>(type: "uuid", nullable: false),
                    ExecutionOrderId = table.Column<Guid>(type: "uuid", nullable: false),
                    PurchaseOrderId = table.Column<Guid>(type: "uuid", nullable: false),
                    PaymentId = table.Column<Guid>(type: "uuid", nullable: false),
                    IssuedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Amount = table.Column<decimal>(type: "numeric", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DELIVERY_INVOICE", x => x.Id);
                    table.CheckConstraint("CK_DELIVERY_INVOICE_Amount", "\"Amount\" >= 0");
                    table.ForeignKey(
                        name: "FK_DELIVERY_INVOICE_DELIVERY_BILLING_AGREEMENT_SalesOrderId",
                        column: x => x.SalesOrderId,
                        principalTable: "DELIVERY_BILLING_AGREEMENT",
                        principalColumn: "SalesOrderId",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_DELIVERY_INVOICE_PAYMENT_PaymentId",
                        column: x => x.PaymentId,
                        principalTable: "PAYMENT",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_DELIVERY_INVOICE_PURCHASE_ORDER_PurchaseOrderId",
                        column: x => x.PurchaseOrderId,
                        principalTable: "PURCHASE_ORDER",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_DELIVERY_INVOICE_SALES_ORDER_ExecutionOrderId",
                        column: x => x.ExecutionOrderId,
                        principalTable: "SALES_ORDER",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "DELIVERY_INVOICE_LINE",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    InvoiceId = table.Column<Guid>(type: "uuid", nullable: false),
                    ReceiptConfirmationId = table.Column<Guid>(type: "uuid", nullable: true),
                    ShipmentId = table.Column<Guid>(type: "uuid", nullable: false),
                    SalesOrderLineId = table.Column<Guid>(type: "uuid", nullable: false),
                    WaveLineId = table.Column<Guid>(type: "uuid", nullable: false),
                    ProductId = table.Column<Guid>(type: "uuid", nullable: false),
                    BatchId = table.Column<Guid>(type: "uuid", nullable: false),
                    Sku = table.Column<string>(type: "text", nullable: false),
                    BatchCode = table.Column<string>(type: "text", nullable: false),
                    Quantity = table.Column<decimal>(type: "numeric", nullable: false),
                    RemainingPercent = table.Column<decimal>(type: "numeric", nullable: false),
                    CeilingUnitPrice = table.Column<decimal>(type: "numeric", nullable: false),
                    ActualUnitPrice = table.Column<decimal>(type: "numeric", nullable: false),
                    UnitPrice = table.Column<decimal>(type: "numeric", nullable: false),
                    Amount = table.Column<decimal>(type: "numeric", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DELIVERY_INVOICE_LINE", x => x.Id);
                    table.CheckConstraint("CK_DELIVERY_INVOICE_LINE_Price", " \"Quantity\" > 0 AND \"Amount\" >= 0 AND \"UnitPrice\" >= 0 AND \"UnitPrice\" = LEAST(\"CeilingUnitPrice\", \"ActualUnitPrice\") ");
                    table.ForeignKey(
                        name: "FK_DELIVERY_INVOICE_LINE_BATCH_BatchId",
                        column: x => x.BatchId,
                        principalTable: "BATCH",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_DELIVERY_INVOICE_LINE_DELIVERY_INVOICE_InvoiceId",
                        column: x => x.InvoiceId,
                        principalTable: "DELIVERY_INVOICE",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_DELIVERY_INVOICE_LINE_RECEIPT_CONFIRMATION_ReceiptConfirmat~",
                        column: x => x.ReceiptConfirmationId,
                        principalTable: "RECEIPT_CONFIRMATION",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_DELIVERY_INVOICE_LINE_SALES_ORDER_LINE_SalesOrderLineId",
                        column: x => x.SalesOrderLineId,
                        principalTable: "SALES_ORDER_LINE",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_DELIVERY_INVOICE_LINE_SHIPMENT_ShipmentId",
                        column: x => x.ShipmentId,
                        principalTable: "SHIPMENT",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PICKING_LIST_ExecutionOrderId_WarehouseId_BackorderPart",
                table: "PICKING_LIST",
                columns: new[] { "ExecutionOrderId", "WarehouseId", "BackorderPart" },
                unique: true,
                filter: "\"ExecutionOrderId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_PICKING_LIST_PurchaseOrderId_WarehouseId_BackorderPart",
                table: "PICKING_LIST",
                columns: new[] { "PurchaseOrderId", "WarehouseId", "BackorderPart" },
                unique: true,
                filter: "\"ExecutionOrderId\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_DELIVERY_BILLING_AGREEMENT_PurchaseOrderId",
                table: "DELIVERY_BILLING_AGREEMENT",
                column: "PurchaseOrderId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_DELIVERY_INVOICE_ExecutionOrderId",
                table: "DELIVERY_INVOICE",
                column: "ExecutionOrderId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_DELIVERY_INVOICE_InvoiceCode",
                table: "DELIVERY_INVOICE",
                column: "InvoiceCode",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_DELIVERY_INVOICE_PaymentId",
                table: "DELIVERY_INVOICE",
                column: "PaymentId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_DELIVERY_INVOICE_PurchaseOrderId",
                table: "DELIVERY_INVOICE",
                column: "PurchaseOrderId");

            migrationBuilder.CreateIndex(
                name: "IX_DELIVERY_INVOICE_SalesOrderId",
                table: "DELIVERY_INVOICE",
                column: "SalesOrderId");

            migrationBuilder.CreateIndex(
                name: "IX_DELIVERY_INVOICE_LINE_BatchId",
                table: "DELIVERY_INVOICE_LINE",
                column: "BatchId");

            migrationBuilder.CreateIndex(
                name: "IX_DELIVERY_INVOICE_LINE_InvoiceId",
                table: "DELIVERY_INVOICE_LINE",
                column: "InvoiceId");

            migrationBuilder.CreateIndex(
                name: "IX_DELIVERY_INVOICE_LINE_ReceiptConfirmationId",
                table: "DELIVERY_INVOICE_LINE",
                column: "ReceiptConfirmationId");

            migrationBuilder.CreateIndex(
                name: "IX_DELIVERY_INVOICE_LINE_SalesOrderLineId",
                table: "DELIVERY_INVOICE_LINE",
                column: "SalesOrderLineId");

            migrationBuilder.CreateIndex(
                name: "IX_DELIVERY_INVOICE_LINE_ShipmentId",
                table: "DELIVERY_INVOICE_LINE",
                column: "ShipmentId");

            migrationBuilder.AddForeignKey(
                name: "FK_PICKING_LIST_SALES_ORDER_ExecutionOrderId",
                table: "PICKING_LIST",
                column: "ExecutionOrderId",
                principalTable: "SALES_ORDER",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DELETE FROM "SYS_ROLE_PERMISSION" WHERE "PermissionKey" IN ('api:DeliveryPlans.Billing','api:DeliveryPlans.BillingStatuses');
                DELETE FROM "SYS_SCREEN_API_MAPPING" WHERE "ApiCode" IN ('api:DeliveryPlans.Billing','api:DeliveryPlans.BillingStatuses');
                """);
            migrationBuilder.DropForeignKey(
                name: "FK_PICKING_LIST_SALES_ORDER_ExecutionOrderId",
                table: "PICKING_LIST");

            migrationBuilder.DropTable(
                name: "DELIVERY_BILLING_REVISION");

            migrationBuilder.DropTable(
                name: "DELIVERY_INVOICE_LINE");

            migrationBuilder.DropTable(
                name: "DELIVERY_INVOICE");

            migrationBuilder.DropTable(
                name: "DELIVERY_BILLING_AGREEMENT");

            migrationBuilder.DropIndex(
                name: "IX_PICKING_LIST_ExecutionOrderId_WarehouseId_BackorderPart",
                table: "PICKING_LIST");

            migrationBuilder.DropIndex(
                name: "IX_PICKING_LIST_PurchaseOrderId_WarehouseId_BackorderPart",
                table: "PICKING_LIST");

            migrationBuilder.DropColumn(
                name: "ExecutionOrderId",
                table: "PICKING_LIST");

            migrationBuilder.DropColumn(
                name: "BillingPricePartsJson",
                table: "ALLOCATION");

            migrationBuilder.DropColumn(
                name: "BillingWaveLineId",
                table: "ALLOCATION");

            migrationBuilder.CreateIndex(
                name: "IX_PICKING_LIST_PurchaseOrderId_WarehouseId_BackorderPart",
                table: "PICKING_LIST",
                columns: new[] { "PurchaseOrderId", "WarehouseId", "BackorderPart" },
                unique: true);
        }
    }
}
