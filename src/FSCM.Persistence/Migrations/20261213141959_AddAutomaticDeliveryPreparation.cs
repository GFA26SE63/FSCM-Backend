using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FSCM.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddAutomaticDeliveryPreparation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                INSERT INTO "SYS_SCREEN_API_MAPPING" ("BusinessRole", "ApiCode", "ScreenCode")
                SELECT profile, operation, screen FROM unnest(ARRAY['Admin','Operator']) profile
                CROSS JOIN (VALUES ('api:DeliveryPlans.PrepareReady','orders'), ('api:DeliveryPlanning.PrepareReady','allocation')) AS operations(operation,screen)
                ON CONFLICT DO NOTHING;
                INSERT INTO "SYS_ROLE_PERMISSION" ("Id", "RoleId", "PermissionKey", "CreatedAt")
                SELECT gen_random_uuid(), r."Id", m."ApiCode", now() FROM "SYS_ROLE" r
                JOIN "SYS_SCREEN_API_MAPPING" m ON m."BusinessRole" = r."BaseRole"
                WHERE m."ApiCode" IN ('api:DeliveryPlans.PrepareReady','api:DeliveryPlanning.PrepareReady')
                  AND r."BaseRole" IN ('Admin','Operator')
                  AND EXISTS (SELECT 1 FROM "SYS_ROLE_PERMISSION" p WHERE p."RoleId"=r."Id" AND p."PermissionKey"='api:DeliveryPlans.Prepare')
                  AND EXISTS (SELECT 1 FROM "SYS_ROLE_PERMISSION" p WHERE p."RoleId"=r."Id" AND p."PermissionKey"=m."ScreenCode")
                  AND NOT EXISTS (SELECT 1 FROM "SYS_ROLE_PERMISSION" p WHERE p."RoleId"=r."Id" AND p."PermissionKey"=m."ApiCode")
                GROUP BY r."Id", m."ApiCode";
                """);
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "NextPreparationAttemptAt",
                table: "DELIVERY_WAVE",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "PreparationAttemptedAt",
                table: "DELIVERY_WAVE",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PreparationError",
                table: "DELIVERY_WAVE",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DELETE FROM "SYS_ROLE_PERMISSION" WHERE "PermissionKey" IN ('api:DeliveryPlans.PrepareReady','api:DeliveryPlanning.PrepareReady');
                DELETE FROM "SYS_SCREEN_API_MAPPING" WHERE "ApiCode" IN ('api:DeliveryPlans.PrepareReady','api:DeliveryPlanning.PrepareReady');
                """);
            migrationBuilder.DropColumn(
                name: "NextPreparationAttemptAt",
                table: "DELIVERY_WAVE");

            migrationBuilder.DropColumn(
                name: "PreparationAttemptedAt",
                table: "DELIVERY_WAVE");

            migrationBuilder.DropColumn(
                name: "PreparationError",
                table: "DELIVERY_WAVE");
        }
    }
}
