using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FSCM.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CaptureProductionPlanOrders : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "SourceOrdersJson",
                table: "PRODUCTION_PLAN_LINE",
                type: "jsonb",
                nullable: true);

            migrationBuilder.Sql("""
                INSERT INTO "SYS_SCREEN_API_MAPPING" ("BusinessRole", "ApiCode", "ScreenCode")
                SELECT "BusinessRole", 'api:ProductionPlans.Orders', "ScreenCode"
                FROM "SYS_SCREEN_API_MAPPING"
                WHERE "ApiCode" = 'api:ProductionPlans.Get' AND "ScreenCode" = 'production-plans'
                  AND "BusinessRole" IN ('Admin', 'Operator')
                ON CONFLICT DO NOTHING;

                INSERT INTO "SYS_ROLE_PERMISSION" ("Id", "RoleId", "PermissionKey", "CreatedAt")
                SELECT gen_random_uuid(), p."RoleId", 'api:ProductionPlans.Orders', now()
                FROM "SYS_ROLE_PERMISSION" p
                JOIN "SYS_ROLE" r ON r."Id" = p."RoleId"
                WHERE p."PermissionKey" = 'api:ProductionPlans.Get'
                  AND r."IsSystem" AND r."Code" IN ('Admin', 'Operator')
                ON CONFLICT DO NOTHING;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DELETE FROM "SYS_ROLE_PERMISSION" WHERE "PermissionKey" = 'api:ProductionPlans.Orders';
                DELETE FROM "SYS_SCREEN_API_MAPPING" WHERE "ApiCode" = 'api:ProductionPlans.Orders';
                """);

            migrationBuilder.DropColumn(
                name: "SourceOrdersJson",
                table: "PRODUCTION_PLAN_LINE");
        }
    }
}
