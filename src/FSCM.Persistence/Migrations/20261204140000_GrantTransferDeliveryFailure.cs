using FSCM.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace FSCM.Persistence.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261204140000_GrantTransferDeliveryFailure")]
public sealed class GrantTransferDeliveryFailure : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        INSERT INTO "SYS_SCREEN_API_MAPPING" ("BusinessRole", "ApiCode", "ScreenCode")
        SELECT "BusinessRole", 'api:TransportDispatches.FailTransfer', "ScreenCode"
        FROM "SYS_SCREEN_API_MAPPING"
        WHERE "ApiCode" = 'api:TransportDispatches.AssignTransfer'
        ON CONFLICT DO NOTHING;

        INSERT INTO "SYS_ROLE_PERMISSION" ("Id", "RoleId", "PermissionKey", "CreatedAt")
        SELECT gen_random_uuid(), "RoleId", 'api:TransportDispatches.FailTransfer', now()
        FROM "SYS_ROLE_PERMISSION" AS assignment
        WHERE "PermissionKey" = 'api:TransportDispatches.AssignTransfer'
          AND NOT EXISTS (
              SELECT 1 FROM "SYS_ROLE_PERMISSION" AS failure
              WHERE failure."RoleId" = assignment."RoleId"
                AND failure."PermissionKey" = 'api:TransportDispatches.FailTransfer'
          );
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DELETE FROM "SYS_ROLE_PERMISSION" WHERE "PermissionKey" = 'api:TransportDispatches.FailTransfer';
        DELETE FROM "SYS_SCREEN_API_MAPPING" WHERE "ApiCode" = 'api:TransportDispatches.FailTransfer';
        """);
}
