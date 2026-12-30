using FSCM.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace FSCM.Persistence.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261230090000_MapProductionVarianceReport")]
public sealed class MapProductionVarianceReport : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        INSERT INTO "SYS_SCREEN_API_MAPPING" ("BusinessRole","ApiCode","ScreenCode")
        SELECT profile, 'api:BusinessReports.ProductionVariance', 'reports'
        FROM unnest(ARRAY['Admin','Operator']) AS profile
        ON CONFLICT ("BusinessRole","ApiCode","ScreenCode") DO NOTHING;

        INSERT INTO "SYS_ROLE_PERMISSION" ("Id","RoleId","PermissionKey","CreatedAt")
        SELECT gen_random_uuid(), role."Id", 'api:BusinessReports.ProductionVariance', now()
        FROM "SYS_ROLE" AS role
        WHERE role."BaseRole" IN ('Admin','Operator') AND EXISTS (
            SELECT 1 FROM "SYS_ROLE_PERMISSION" AS existing
            WHERE existing."RoleId" = role."Id" AND existing."PermissionKey" = 'api:ProductionPlans.List')
        ON CONFLICT ("RoleId","PermissionKey") DO NOTHING;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DELETE FROM "SYS_SCREEN_API_MAPPING" WHERE "ApiCode" = 'api:BusinessReports.ProductionVariance';
        DELETE FROM "SYS_ROLE_PERMISSION" WHERE "PermissionKey" = 'api:BusinessReports.ProductionVariance';
        """);
}
