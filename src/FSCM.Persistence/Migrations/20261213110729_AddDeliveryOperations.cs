using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FSCM.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddDeliveryOperations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
INSERT INTO "SYS_SCREEN_API_MAPPING" ("BusinessRole","ApiCode","ScreenCode")
SELECT profile,operation,'orders' FROM unnest(ARRAY['Admin','Operator']) profile
CROSS JOIN unnest(ARRAY['api:DeliveryPlans.RenewHold','api:DeliveryPlans.ReleaseHold','api:RetailerDeliveryPolicies.Get']) operation
ON CONFLICT DO NOTHING;
INSERT INTO "SYS_SCREEN_API_MAPPING" ("BusinessRole","ApiCode","ScreenCode") VALUES
('Admin','api:RetailerDeliveryPolicies.Get','retailers'),('Operator','api:RetailerDeliveryPolicies.Get','retailers'),
('Admin','api:RetailerDeliveryPolicies.Update','retailers') ON CONFLICT DO NOTHING;
INSERT INTO "SYS_ROLE_PERMISSION" ("Id","RoleId","PermissionKey","CreatedAt")
SELECT gen_random_uuid(),r."Id",m."ApiCode",now() FROM "SYS_ROLE" r
JOIN "SYS_SCREEN_API_MAPPING" m ON m."BusinessRole"=r."BaseRole"
WHERE m."ApiCode" IN ('api:DeliveryPlans.RenewHold','api:DeliveryPlans.ReleaseHold','api:RetailerDeliveryPolicies.Get','api:RetailerDeliveryPolicies.Update')
AND EXISTS (SELECT 1 FROM "SYS_ROLE_PERMISSION" p WHERE p."RoleId"=r."Id" AND p."PermissionKey"=m."ScreenCode")
AND NOT EXISTS (SELECT 1 FROM "SYS_ROLE_PERMISSION" p WHERE p."RoleId"=r."Id" AND p."PermissionKey"=m."ApiCode")
GROUP BY r."Id",m."ApiCode";
""");
            migrationBuilder.AddColumn<string>(
                name: "BookingKey",
                table: "DELIVERY_WAVE",
                type: "character varying(240)",
                maxLength: 240,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "BookingReference",
                table: "DELIVERY_WAVE",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "BookingStatus",
                table: "DELIVERY_WAVE",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "NotRequired");

            migrationBuilder.AddColumn<string>(
                name: "CancellationReason",
                table: "DELIVERY_WAVE",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "CancelledAt",
                table: "DELIVERY_WAVE",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "SlotEnd",
                table: "DELIVERY_WAVE",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "SlotStart",
                table: "DELIVERY_WAVE",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AcceptedTermsJson",
                table: "DELIVERY_PLAN",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "BookingRequired",
                table: "DELIVERY_PLAN",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "ConfirmedCustomerKey",
                table: "DELIVERY_PLAN",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "CustomerPickup",
                table: "DELIVERY_PLAN",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "ExpiryAction",
                table: "DELIVERY_PLAN",
                type: "character varying(30)",
                maxLength: 30,
                nullable: false,
                defaultValue: "AwaitDecision");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "HoldExpiresAt",
                table: "DELIVERY_PLAN",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "HoldHours",
                table: "DELIVERY_PLAN",
                type: "integer",
                nullable: false,
                defaultValue: 24);

            migrationBuilder.AddColumn<string>(
                name: "HoldStatus",
                table: "DELIVERY_PLAN",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "Active");

            migrationBuilder.AddColumn<DateOnly>(
                name: "LatestArrivalDate",
                table: "DELIVERY_PLAN",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "MaximumDeliveries",
                table: "DELIVERY_PLAN",
                type: "integer",
                nullable: false,
                defaultValue: 100);

            migrationBuilder.AddColumn<decimal>(
                name: "MinimumDeliveryCartons",
                table: "DELIVERY_PLAN",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<string>(
                name: "MinimumDeliveryOverrideReason",
                table: "DELIVERY_PLAN",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ProposedCancellationsJson",
                table: "DELIVERY_PLAN",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "RetailerPolicyVersion",
                table: "DELIVERY_PLAN",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ShortageDisposition",
                table: "DELIVERY_PLAN",
                type: "character varying(30)",
                maxLength: 30,
                nullable: false,
                defaultValue: "Backorder");

            migrationBuilder.AddColumn<string>(
                name: "ShortageReason",
                table: "DELIVERY_PLAN",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ShortageState",
                table: "DELIVERY_PLAN",
                type: "character varying(30)",
                maxLength: 30,
                nullable: false,
                defaultValue: "Open");

            migrationBuilder.CreateTable(
                name: "DELIVERY_DEMAND_CANCELLATION",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    DeliveryPlanId = table.Column<Guid>(type: "uuid", nullable: false),
                    ProductId = table.Column<Guid>(type: "uuid", nullable: false),
                    Quantity = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    Reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    Source = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    ActorUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DELIVERY_DEMAND_CANCELLATION", x => x.Id);
                    table.CheckConstraint("CK_DELIVERY_CANCEL_Quantity", "\"Quantity\" > 0");
                    table.ForeignKey(
                        name: "FK_DELIVERY_DEMAND_CANCELLATION_DELIVERY_PLAN_DeliveryPlanId",
                        column: x => x.DeliveryPlanId,
                        principalTable: "DELIVERY_PLAN",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_DELIVERY_DEMAND_CANCELLATION_PRODUCT_ProductId",
                        column: x => x.ProductId,
                        principalTable: "PRODUCT",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_DELIVERY_DEMAND_CANCELLATION_USER_ACCOUNT_ActorUserId",
                        column: x => x.ActorUserId,
                        principalTable: "USER_ACCOUNT",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "DELIVERY_RETAILER_POLICY",
                columns: table => new
                {
                    RetailerId = table.Column<Guid>(type: "uuid", nullable: false),
                    Version = table.Column<int>(type: "integer", nullable: false),
                    TermsJson = table.Column<string>(type: "jsonb", nullable: false),
                    MaximumBackorderDays = table.Column<int>(type: "integer", nullable: true),
                    AgreementReference = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    UpdatedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DELIVERY_RETAILER_POLICY", x => x.RetailerId);
                    table.ForeignKey(
                        name: "FK_DELIVERY_RETAILER_POLICY_RETAILER_RetailerId",
                        column: x => x.RetailerId,
                        principalTable: "RETAILER",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_DELIVERY_RETAILER_POLICY_USER_ACCOUNT_UpdatedByUserId",
                        column: x => x.UpdatedByUserId,
                        principalTable: "USER_ACCOUNT",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_DELIVERY_WAVE_BookingKey",
                table: "DELIVERY_WAVE",
                column: "BookingKey",
                unique: true,
                filter: "\"BookingKey\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_DELIVERY_PLAN_HoldStatus_HoldExpiresAt",
                table: "DELIVERY_PLAN",
                columns: new[] { "HoldStatus", "HoldExpiresAt" });

            migrationBuilder.CreateIndex(
                name: "IX_DELIVERY_DEMAND_CANCELLATION_ActorUserId",
                table: "DELIVERY_DEMAND_CANCELLATION",
                column: "ActorUserId");

            migrationBuilder.CreateIndex(
                name: "IX_DELIVERY_DEMAND_CANCELLATION_DeliveryPlanId_ProductId",
                table: "DELIVERY_DEMAND_CANCELLATION",
                columns: new[] { "DeliveryPlanId", "ProductId" });

            migrationBuilder.CreateIndex(
                name: "IX_DELIVERY_DEMAND_CANCELLATION_ProductId",
                table: "DELIVERY_DEMAND_CANCELLATION",
                column: "ProductId");

            migrationBuilder.CreateIndex(
                name: "IX_DELIVERY_RETAILER_POLICY_UpdatedByUserId",
                table: "DELIVERY_RETAILER_POLICY",
                column: "UpdatedByUserId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "DELIVERY_DEMAND_CANCELLATION");

            migrationBuilder.DropTable(
                name: "DELIVERY_RETAILER_POLICY");

            migrationBuilder.DropIndex(
                name: "IX_DELIVERY_WAVE_BookingKey",
                table: "DELIVERY_WAVE");

            migrationBuilder.DropIndex(
                name: "IX_DELIVERY_PLAN_HoldStatus_HoldExpiresAt",
                table: "DELIVERY_PLAN");

            migrationBuilder.DropColumn(
                name: "BookingKey",
                table: "DELIVERY_WAVE");

            migrationBuilder.DropColumn(
                name: "BookingReference",
                table: "DELIVERY_WAVE");

            migrationBuilder.DropColumn(
                name: "BookingStatus",
                table: "DELIVERY_WAVE");

            migrationBuilder.DropColumn(
                name: "CancellationReason",
                table: "DELIVERY_WAVE");

            migrationBuilder.DropColumn(
                name: "CancelledAt",
                table: "DELIVERY_WAVE");

            migrationBuilder.DropColumn(
                name: "SlotEnd",
                table: "DELIVERY_WAVE");

            migrationBuilder.DropColumn(
                name: "SlotStart",
                table: "DELIVERY_WAVE");

            migrationBuilder.DropColumn(
                name: "AcceptedTermsJson",
                table: "DELIVERY_PLAN");

            migrationBuilder.DropColumn(
                name: "BookingRequired",
                table: "DELIVERY_PLAN");

            migrationBuilder.DropColumn(
                name: "ConfirmedCustomerKey",
                table: "DELIVERY_PLAN");

            migrationBuilder.DropColumn(
                name: "CustomerPickup",
                table: "DELIVERY_PLAN");

            migrationBuilder.DropColumn(
                name: "ExpiryAction",
                table: "DELIVERY_PLAN");

            migrationBuilder.DropColumn(
                name: "HoldExpiresAt",
                table: "DELIVERY_PLAN");

            migrationBuilder.DropColumn(
                name: "HoldHours",
                table: "DELIVERY_PLAN");

            migrationBuilder.DropColumn(
                name: "HoldStatus",
                table: "DELIVERY_PLAN");

            migrationBuilder.DropColumn(
                name: "LatestArrivalDate",
                table: "DELIVERY_PLAN");

            migrationBuilder.DropColumn(
                name: "MaximumDeliveries",
                table: "DELIVERY_PLAN");

            migrationBuilder.DropColumn(
                name: "MinimumDeliveryCartons",
                table: "DELIVERY_PLAN");

            migrationBuilder.DropColumn(
                name: "MinimumDeliveryOverrideReason",
                table: "DELIVERY_PLAN");

            migrationBuilder.DropColumn(
                name: "ProposedCancellationsJson",
                table: "DELIVERY_PLAN");

            migrationBuilder.DropColumn(
                name: "RetailerPolicyVersion",
                table: "DELIVERY_PLAN");

            migrationBuilder.DropColumn(
                name: "ShortageDisposition",
                table: "DELIVERY_PLAN");

            migrationBuilder.DropColumn(
                name: "ShortageReason",
                table: "DELIVERY_PLAN");

            migrationBuilder.DropColumn(
                name: "ShortageState",
                table: "DELIVERY_PLAN");
        }
    }
}
