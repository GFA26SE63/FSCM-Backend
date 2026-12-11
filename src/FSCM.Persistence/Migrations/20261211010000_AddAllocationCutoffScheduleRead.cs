using FSCM.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace FSCM.Persistence.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261211010000_AddAllocationCutoffScheduleRead")]
public sealed class AddAllocationCutoffScheduleRead : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        INSERT INTO "SYS_SCREEN_API_MAPPING" ("BusinessRole", "ApiCode", "ScreenCode")
        SELECT "BusinessRole", 'api:PurchaseOrderBatches.Schedule', "ScreenCode"
        FROM "SYS_SCREEN_API_MAPPING" WHERE "ApiCode" = 'api:PurchaseOrderBatches.List'
        ON CONFLICT DO NOTHING;
        INSERT INTO "SYS_ROLE_PERMISSION" ("Id", "RoleId", "PermissionKey", "CreatedAt")
        SELECT gen_random_uuid(), "RoleId", 'api:PurchaseOrderBatches.Schedule', now()
        FROM "SYS_ROLE_PERMISSION" WHERE "PermissionKey" = 'api:PurchaseOrderBatches.List'
        ON CONFLICT DO NOTHING;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DELETE FROM "SYS_SCREEN_API_MAPPING" WHERE "ApiCode" = 'api:PurchaseOrderBatches.Schedule';
        DELETE FROM "SYS_ROLE_PERMISSION" WHERE "PermissionKey" = 'api:PurchaseOrderBatches.Schedule';
        """);
}
