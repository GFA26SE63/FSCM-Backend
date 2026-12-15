using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FSCM.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class MasterPlanV2 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                INSERT INTO "SYS_SCREEN_API_MAPPING" ("BusinessRole", "ApiCode", "ScreenCode")
                SELECT "BusinessRole", 'api:ProductionPlans.Analysis', "ScreenCode"
                FROM "SYS_SCREEN_API_MAPPING"
                WHERE "ApiCode" = 'api:ProductionPlans.Orders' AND "ScreenCode" = 'production-plans'
                  AND "BusinessRole" IN ('Admin', 'Operator')
                ON CONFLICT DO NOTHING;

                INSERT INTO "SYS_ROLE_PERMISSION" ("Id", "RoleId", "PermissionKey", "CreatedAt")
                SELECT gen_random_uuid(), p."RoleId", 'api:ProductionPlans.Analysis', now()
                FROM "SYS_ROLE_PERMISSION" p
                JOIN "SYS_ROLE" r ON r."Id" = p."RoleId"
                WHERE p."PermissionKey" = 'api:ProductionPlans.Orders'
                  AND r."IsSystem" AND r."Code" IN ('Admin', 'Operator')
                ON CONFLICT DO NOTHING;
                """);

            migrationBuilder.AddColumn<string>(
                name: "AnalysisJson",
                table: "PRODUCTION_PLAN_LINE",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "TransitDays",
                table: "PRODUCTION_PLAN_LINE",
                type: "integer",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<int>(
                name: "AlgorithmVersion",
                table: "PRODUCTION_PLAN",
                type: "integer",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<bool>(
                name: "Blocked",
                table: "PRODUCTION_PLAN",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateOnly>(
                name: "ForecastAsOf",
                table: "PRODUCTION_PLAN",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PolicyJson",
                table: "PRODUCTION_PLAN",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<string[]>(
                name: "Warnings",
                table: "PRODUCTION_PLAN",
                type: "text[]",
                nullable: false,
                defaultValueSql: "ARRAY[]::text[]");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DELETE FROM "SYS_ROLE_PERMISSION" WHERE "PermissionKey" = 'api:ProductionPlans.Analysis';
                DELETE FROM "SYS_SCREEN_API_MAPPING" WHERE "ApiCode" = 'api:ProductionPlans.Analysis';
                """);

            migrationBuilder.DropColumn(
                name: "AnalysisJson",
                table: "PRODUCTION_PLAN_LINE");

            migrationBuilder.DropColumn(
                name: "TransitDays",
                table: "PRODUCTION_PLAN_LINE");

            migrationBuilder.DropColumn(
                name: "AlgorithmVersion",
                table: "PRODUCTION_PLAN");

            migrationBuilder.DropColumn(
                name: "Blocked",
                table: "PRODUCTION_PLAN");

            migrationBuilder.DropColumn(
                name: "ForecastAsOf",
                table: "PRODUCTION_PLAN");

            migrationBuilder.DropColumn(
                name: "PolicyJson",
                table: "PRODUCTION_PLAN");

            migrationBuilder.DropColumn(
                name: "Warnings",
                table: "PRODUCTION_PLAN");
        }
    }
}
