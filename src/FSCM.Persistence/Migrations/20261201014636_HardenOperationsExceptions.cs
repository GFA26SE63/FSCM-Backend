using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FSCM.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class HardenOperationsExceptions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ReceiptRequestHash",
                table: "WAREHOUSE_TRANSFER_EVENT",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "QuarantineLocation",
                table: "WAREHOUSE_DOCUMENT_CARTON",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ReceiptDisposition",
                table: "WAREHOUSE_DOCUMENT_CARTON",
                type: "character varying(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ReceiptReason",
                table: "WAREHOUSE_DOCUMENT_CARTON",
                type: "character varying(300)",
                maxLength: 300,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ResolvedAt",
                table: "WAREHOUSE_DOCUMENT_CARTON",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "NextAttemptAt",
                table: "FACTORY_RECEIPT_SYNC",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "PREPAID_PAYOS_CHECKOUT",
                columns: table => new
                {
                    OrderCode = table.Column<long>(type: "bigint", nullable: false),
                    PaymentId = table.Column<Guid>(type: "uuid", nullable: false),
                    PaymentLinkId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PREPAID_PAYOS_CHECKOUT", x => x.OrderCode);
                    table.ForeignKey(
                        name: "FK_PREPAID_PAYOS_CHECKOUT_PAYMENT_PaymentId",
                        column: x => x.PaymentId,
                        principalTable: "PAYMENT",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "PREPAID_PAYOS_TRANSFER",
                columns: table => new
                {
                    Reference = table.Column<string>(type: "character varying(74)", maxLength: 74, nullable: false),
                    PaymentId = table.Column<Guid>(type: "uuid", nullable: false),
                    OrderCode = table.Column<long>(type: "bigint", nullable: false),
                    PaymentLinkId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Amount = table.Column<long>(type: "bigint", nullable: false),
                    Currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    TransferredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    RecordedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ExceptionReason = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    ResolvedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ResolvedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    ResolutionNote = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    EvidenceReference = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PREPAID_PAYOS_TRANSFER", x => x.Reference);
                    table.ForeignKey(
                        name: "FK_PREPAID_PAYOS_TRANSFER_PAYMENT_PaymentId",
                        column: x => x.PaymentId,
                        principalTable: "PAYMENT",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PREPAID_PAYOS_TRANSFER_USER_ACCOUNT_ResolvedByUserId",
                        column: x => x.ResolvedByUserId,
                        principalTable: "USER_ACCOUNT",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_FACTORY_RECEIPT_SYNC_SyncedAt_NextAttemptAt",
                table: "FACTORY_RECEIPT_SYNC",
                columns: new[] { "SyncedAt", "NextAttemptAt" });

            migrationBuilder.CreateIndex(
                name: "IX_PREPAID_PAYOS_CHECKOUT_PaymentId",
                table: "PREPAID_PAYOS_CHECKOUT",
                column: "PaymentId");

            migrationBuilder.CreateIndex(
                name: "IX_PREPAID_PAYOS_CHECKOUT_PaymentLinkId",
                table: "PREPAID_PAYOS_CHECKOUT",
                column: "PaymentLinkId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PREPAID_PAYOS_TRANSFER_PaymentId",
                table: "PREPAID_PAYOS_TRANSFER",
                column: "PaymentId");

            migrationBuilder.CreateIndex(
                name: "IX_PREPAID_PAYOS_TRANSFER_ResolvedByUserId",
                table: "PREPAID_PAYOS_TRANSFER",
                column: "ResolvedByUserId");

            migrationBuilder.Sql("""
                INSERT INTO "PREPAID_PAYOS_CHECKOUT" ("OrderCode", "PaymentId", "PaymentLinkId")
                SELECT "PayOsOrderCode", "Id", "PayOsPaymentLinkId" FROM "PAYMENT"
                WHERE "PayOsOrderCode" IS NOT NULL AND NULLIF("PayOsPaymentLinkId", '') IS NOT NULL
                ON CONFLICT DO NOTHING;

                INSERT INTO "PREPAID_PAYOS_CHECKOUT" ("OrderCode", "PaymentId", "PaymentLinkId")
                SELECT (a."NewValues"->>'PayOsOrderCode')::bigint, a."EntityId", a."NewValues"->>'PayOsPaymentLinkId'
                FROM "AUDIT_LOG" a JOIN "PAYMENT" p ON p."Id" = a."EntityId"
                WHERE a."EntityName" = 'Payment' AND a."Action" = 'PayOsCheckoutCreated'
                  AND a."NewValues"->>'PayOsOrderCode' ~ '^[0-9]{1,16}$'
                  AND length(a."NewValues"->>'PayOsPaymentLinkId') BETWEEN 1 AND 100
                ORDER BY a."CreatedAt" DESC, a."Id"
                ON CONFLICT DO NOTHING;

                INSERT INTO "SYS_SCREEN_API_MAPPING" ("BusinessRole", "ApiCode", "ScreenCode")
                SELECT profile, operation, 'debts'
                FROM unnest(ARRAY['Admin','Operator']) profile
                CROSS JOIN unnest(ARRAY['api:Payments.ListPayOsReconciliations','api:Payments.ResolvePayOsReconciliation']) operation
                ON CONFLICT DO NOTHING;

                INSERT INTO "SYS_SCREEN_API_MAPPING" ("BusinessRole", "ApiCode", "ScreenCode")
                VALUES ('Admin', 'api:Shipments.CorrectReceipt', 'orders')
                ON CONFLICT DO NOTHING;

                INSERT INTO "SYS_ROLE_PERMISSION" ("Id", "RoleId", "PermissionKey", "CreatedAt")
                SELECT gen_random_uuid(), r."Id", m."ApiCode", now()
                FROM "SYS_ROLE" r JOIN "SYS_SCREEN_API_MAPPING" m ON m."BusinessRole" = r."BaseRole"
                WHERE r."IsSystem" = TRUE
                  AND m."ApiCode" IN ('api:Payments.ListPayOsReconciliations','api:Payments.ResolvePayOsReconciliation','api:Shipments.CorrectReceipt')
                  AND EXISTS (SELECT 1 FROM "SYS_ROLE_PERMISSION" p WHERE p."RoleId" = r."Id" AND p."PermissionKey" = m."ScreenCode")
                ON CONFLICT DO NOTHING;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DELETE FROM "SYS_ROLE_PERMISSION" WHERE "PermissionKey" IN
                    ('api:Payments.ListPayOsReconciliations','api:Payments.ResolvePayOsReconciliation','api:Shipments.CorrectReceipt');
                DELETE FROM "SYS_SCREEN_API_MAPPING" WHERE "ApiCode" IN
                    ('api:Payments.ListPayOsReconciliations','api:Payments.ResolvePayOsReconciliation','api:Shipments.CorrectReceipt');
                """);

            migrationBuilder.DropTable(
                name: "PREPAID_PAYOS_CHECKOUT");

            migrationBuilder.DropTable(
                name: "PREPAID_PAYOS_TRANSFER");

            migrationBuilder.DropIndex(
                name: "IX_FACTORY_RECEIPT_SYNC_SyncedAt_NextAttemptAt",
                table: "FACTORY_RECEIPT_SYNC");

            migrationBuilder.DropColumn(
                name: "ReceiptRequestHash",
                table: "WAREHOUSE_TRANSFER_EVENT");

            migrationBuilder.DropColumn(
                name: "QuarantineLocation",
                table: "WAREHOUSE_DOCUMENT_CARTON");

            migrationBuilder.DropColumn(
                name: "ReceiptDisposition",
                table: "WAREHOUSE_DOCUMENT_CARTON");

            migrationBuilder.DropColumn(
                name: "ReceiptReason",
                table: "WAREHOUSE_DOCUMENT_CARTON");

            migrationBuilder.DropColumn(
                name: "ResolvedAt",
                table: "WAREHOUSE_DOCUMENT_CARTON");

            migrationBuilder.DropColumn(
                name: "NextAttemptAt",
                table: "FACTORY_RECEIPT_SYNC");
        }
    }
}
