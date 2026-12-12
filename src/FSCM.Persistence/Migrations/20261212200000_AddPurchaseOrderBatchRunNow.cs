using FSCM.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace FSCM.Persistence.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261212200000_AddPurchaseOrderBatchRunNow")]
public sealed class AddPurchaseOrderBatchRunNow : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        INSERT INTO "SYS_SCREEN_API_MAPPING" ("BusinessRole", "ApiCode", "ScreenCode")
        SELECT "BusinessRole", 'api:PurchaseOrderBatches.RunNow', "ScreenCode"
        FROM "SYS_SCREEN_API_MAPPING" WHERE "ApiCode" = 'api:PurchaseOrderBatches.Approve'
        ON CONFLICT DO NOTHING;
        INSERT INTO "SYS_ROLE_PERMISSION" ("Id", "RoleId", "PermissionKey", "CreatedAt")
        SELECT gen_random_uuid(), "RoleId", 'api:PurchaseOrderBatches.RunNow', now()
        FROM "SYS_ROLE_PERMISSION" WHERE "PermissionKey" = 'api:PurchaseOrderBatches.Approve'
        ON CONFLICT DO NOTHING;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DELETE FROM "SYS_SCREEN_API_MAPPING" WHERE "ApiCode" = 'api:PurchaseOrderBatches.RunNow';
        DELETE FROM "SYS_ROLE_PERMISSION" WHERE "PermissionKey" = 'api:PurchaseOrderBatches.RunNow';
        """);
}
