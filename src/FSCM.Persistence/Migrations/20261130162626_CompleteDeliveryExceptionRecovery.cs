using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FSCM.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CompleteDeliveryExceptionRecovery : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                INSERT INTO "SYS_SCREEN_API_MAPPING" ("BusinessRole","ApiCode","ScreenCode")
                SELECT profile, permission, screen
                FROM unnest(ARRAY['Admin','Operator','WarehouseKeeper','SalesManager','Sales','Retailer']) AS profile
                CROSS JOIN (VALUES
                    ('api:WarehouseDocuments.ReportDeliveryLoss', 'readiness'),
                    ('api:WarehouseDocuments.ConfirmDeliveryLoss', 'readiness'),
                    ('api:WarehouseDocuments.IssueRedelivery', 'warehouse-outbound'),
                    ('api:WarehouseDocuments.ListRedeliveryIssues', 'warehouse-outbound'),
                    ('api:WarehouseDocuments.ResolveZeroCollection', 'complaints')
                ) AS actions(permission, screen)
                ON CONFLICT ("BusinessRole","ApiCode","ScreenCode") DO NOTHING;

                INSERT INTO "SYS_ROLE_PERMISSION" ("Id","RoleId","PermissionKey","CreatedAt")
                SELECT gen_random_uuid(), role."Id", permission, now()
                FROM "SYS_ROLE" role CROSS JOIN unnest(ARRAY[
                    'api:WarehouseDocuments.ReportDeliveryLoss','api:WarehouseDocuments.ConfirmDeliveryLoss',
                    'api:WarehouseDocuments.IssueRedelivery','api:WarehouseDocuments.ListRedeliveryIssues','api:WarehouseDocuments.ResolveZeroCollection'
                ]) AS permission
                WHERE role."IsSystem" AND (role."Code" = 'Admin' OR
                    (role."Code" = 'Operator' AND permission IN (
                        'api:WarehouseDocuments.ReportDeliveryLoss','api:WarehouseDocuments.ResolveZeroCollection')) OR
                    (role."Code" = 'WarehouseKeeper' AND permission IN (
                        'api:WarehouseDocuments.IssueRedelivery','api:WarehouseDocuments.ListRedeliveryIssues')))
                ON CONFLICT ("RoleId","PermissionKey") DO NOTHING;
                """);
            migrationBuilder.DropIndex(
                name: "IX_SHIPMENT_SalesOrderId_WarehouseId",
                table: "SHIPMENT");

            migrationBuilder.DropCheckConstraint(
                name: "CK_REPLACEMENT_CASE_Status",
                table: "REPLACEMENT_CASE");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "CollectionRetryAt",
                table: "WAREHOUSE_RETURN_RECEIPT",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "RetryOfShipmentId",
                table: "SHIPMENT",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "ZeroCollectionWaived",
                table: "RECEIPT_DISCREPANCY",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateIndex(
                name: "IX_SHIPMENT_RetryOfShipmentId",
                table: "SHIPMENT",
                column: "RetryOfShipmentId",
                unique: true,
                filter: "\"RetryOfShipmentId\" IS NOT NULL AND \"Status\" NOT IN ('Received','ClosedUndelivered')");

            migrationBuilder.CreateIndex(
                name: "IX_SHIPMENT_SalesOrderId_WarehouseId",
                table: "SHIPMENT",
                columns: new[] { "SalesOrderId", "WarehouseId" },
                unique: true,
                filter: "\"ReplacementCaseId\" IS NULL AND \"RetryOfShipmentId\" IS NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_REPLACEMENT_CASE_Status",
                table: "REPLACEMENT_CASE",
                sql: "\"Status\" BETWEEN 0 AND 4");

            migrationBuilder.AddForeignKey(
                name: "FK_SHIPMENT_SHIPMENT_RetryOfShipmentId",
                table: "SHIPMENT",
                column: "RetryOfShipmentId",
                principalTable: "SHIPMENT",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DELETE FROM "SYS_SCREEN_API_MAPPING" WHERE "ApiCode" IN (
                    'api:WarehouseDocuments.ReportDeliveryLoss','api:WarehouseDocuments.ConfirmDeliveryLoss',
                    'api:WarehouseDocuments.IssueRedelivery','api:WarehouseDocuments.ListRedeliveryIssues','api:WarehouseDocuments.ResolveZeroCollection');
                DELETE FROM "SYS_ROLE_PERMISSION" WHERE "PermissionKey" IN (
                    'api:WarehouseDocuments.ReportDeliveryLoss','api:WarehouseDocuments.ConfirmDeliveryLoss',
                    'api:WarehouseDocuments.IssueRedelivery','api:WarehouseDocuments.ListRedeliveryIssues','api:WarehouseDocuments.ResolveZeroCollection');
                """);
            migrationBuilder.DropForeignKey(
                name: "FK_SHIPMENT_SHIPMENT_RetryOfShipmentId",
                table: "SHIPMENT");

            migrationBuilder.DropIndex(
                name: "IX_SHIPMENT_RetryOfShipmentId",
                table: "SHIPMENT");

            migrationBuilder.DropIndex(
                name: "IX_SHIPMENT_SalesOrderId_WarehouseId",
                table: "SHIPMENT");

            migrationBuilder.DropCheckConstraint(
                name: "CK_REPLACEMENT_CASE_Status",
                table: "REPLACEMENT_CASE");

            migrationBuilder.DropColumn(
                name: "CollectionRetryAt",
                table: "WAREHOUSE_RETURN_RECEIPT");

            migrationBuilder.DropColumn(
                name: "RetryOfShipmentId",
                table: "SHIPMENT");

            migrationBuilder.DropColumn(
                name: "ZeroCollectionWaived",
                table: "RECEIPT_DISCREPANCY");

            migrationBuilder.CreateIndex(
                name: "IX_SHIPMENT_SalesOrderId_WarehouseId",
                table: "SHIPMENT",
                columns: new[] { "SalesOrderId", "WarehouseId" },
                unique: true,
                filter: "\"ReplacementCaseId\" IS NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_REPLACEMENT_CASE_Status",
                table: "REPLACEMENT_CASE",
                sql: "\"Status\" BETWEEN 0 AND 3");
        }
    }
}
