using FSCM.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace FSCM.Persistence.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261222090000_AddAllocationTraceRead")]
public sealed class AddAllocationTraceRead : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        INSERT INTO "SYS_SCREEN_API_MAPPING" ("BusinessRole", "ApiCode", "ScreenCode")
        SELECT "BusinessRole", split_part("ApiCode", '.', 1) || '.Trace', "ScreenCode"
        FROM "SYS_SCREEN_API_MAPPING"
        WHERE "BusinessRole" IN ('Admin','Operator') AND "ScreenCode" = 'allocation'
          AND "ApiCode" IN ('api:PurchaseOrderBatches.List','api:DeliveryPlanning.Batches')
        ON CONFLICT DO NOTHING;

        INSERT INTO "SYS_ROLE_PERMISSION" ("Id", "RoleId", "PermissionKey", "CreatedAt")
        SELECT gen_random_uuid(), p."RoleId", split_part(p."PermissionKey", '.', 1) || '.Trace', now()
        FROM "SYS_ROLE_PERMISSION" p JOIN "SYS_ROLE" r ON r."Id" = p."RoleId"
        WHERE r."BaseRole" IN ('Admin','Operator')
          AND p."PermissionKey" IN ('api:PurchaseOrderBatches.List','api:DeliveryPlanning.Batches')
        ON CONFLICT DO NOTHING;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DELETE FROM "SYS_ROLE_PERMISSION" WHERE "PermissionKey" IN ('api:PurchaseOrderBatches.Trace','api:DeliveryPlanning.Trace');
        DELETE FROM "SYS_SCREEN_API_MAPPING" WHERE "ApiCode" IN ('api:PurchaseOrderBatches.Trace','api:DeliveryPlanning.Trace');
        """);
}
