using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FSCM.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddProductionCoordination : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "SourceVersion",
                table: "DELIVERY_WAVE_LINE",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "CutoffAt",
                table: "DELIVERY_PLAN",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ImpactReason",
                table: "DELIVERY_PLAN",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsManuallyAdjusted",
                table: "DELIVERY_PLAN",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "PlannedAt",
                table: "DELIVERY_PLAN",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "RequiresReconfirmation",
                table: "DELIVERY_PLAN",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            // Existing schedules have already been proposed; preserve their review state and manual splits.
            migrationBuilder.Sql("""
                UPDATE "DELIVERY_PLAN" SET "PlannedAt" = "UpdatedAt", "CutoffAt" = "CreatedAt", "IsManuallyAdjusted" = TRUE;
                INSERT INTO "SYS_SCREEN_API_MAPPING" ("BusinessRole","ApiCode","ScreenCode")
                SELECT profile, operation, 'allocation' FROM unnest(ARRAY['Admin','Operator']) profile
                CROSS JOIN unnest(ARRAY['api:DeliveryPlanning.Batches','api:DeliveryPlanning.Run']) operation
                ON CONFLICT ("BusinessRole","ApiCode","ScreenCode") DO NOTHING;
                INSERT INTO "SYS_ROLE_PERMISSION" ("Id","RoleId","PermissionKey","CreatedAt")
                SELECT gen_random_uuid(),r."Id",operation,now() FROM "SYS_ROLE" r
                CROSS JOIN unnest(ARRAY['api:DeliveryPlanning.Batches','api:DeliveryPlanning.Run']) operation
                WHERE r."IsSystem" AND r."Code" IN ('Admin','Operator')
                  AND EXISTS (SELECT 1 FROM "SYS_ROLE_PERMISSION" p WHERE p."RoleId"=r."Id" AND p."PermissionKey"='allocation')
                ON CONFLICT ("RoleId","PermissionKey") DO NOTHING;
                """);

            migrationBuilder.CreateIndex(
                name: "IX_DELIVERY_PLAN_Status_CutoffAt",
                table: "DELIVERY_PLAN",
                columns: new[] { "Status", "CutoffAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_DELIVERY_PLAN_Status_CutoffAt",
                table: "DELIVERY_PLAN");

            migrationBuilder.DropColumn(
                name: "SourceVersion",
                table: "DELIVERY_WAVE_LINE");

            migrationBuilder.DropColumn(
                name: "CutoffAt",
                table: "DELIVERY_PLAN");

            migrationBuilder.DropColumn(
                name: "ImpactReason",
                table: "DELIVERY_PLAN");

            migrationBuilder.DropColumn(
                name: "IsManuallyAdjusted",
                table: "DELIVERY_PLAN");

            migrationBuilder.DropColumn(
                name: "PlannedAt",
                table: "DELIVERY_PLAN");

            migrationBuilder.DropColumn(
                name: "RequiresReconfirmation",
                table: "DELIVERY_PLAN");
        }
    }
}
