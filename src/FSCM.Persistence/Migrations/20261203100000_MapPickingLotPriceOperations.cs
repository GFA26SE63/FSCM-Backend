using FSCM.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace FSCM.Persistence.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261203100000_MapPickingLotPriceOperations")]
public sealed class MapPickingLotPriceOperations : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        INSERT INTO "SYS_SCREEN_API_MAPPING" ("BusinessRole","ApiCode","ScreenCode")
        SELECT profile, operation, screen
        FROM unnest(ARRAY['Admin','Operator']) AS profile
        CROSS JOIN (VALUES
            ('api:WarehouseDocuments.PreviewPickingLotPrice','readiness'),
            ('api:WarehouseDocuments.PreviewPickingLotPrice','warehouse-outbound'),
            ('api:BusinessReports.PickingLotDifferences','reports')
        ) AS permissions(operation, screen)
        ON CONFLICT ("BusinessRole","ApiCode","ScreenCode") DO NOTHING;

        INSERT INTO "SYS_ROLE_PERMISSION" ("Id","RoleId","PermissionKey","CreatedAt")
        SELECT gen_random_uuid(), role."Id", permission.operation, now()
        FROM "SYS_ROLE" AS role
        CROSS JOIN (VALUES
            ('api:WarehouseDocuments.PreviewPickingLotPrice','api:WarehouseDocuments.ProposePickingLot'),
            ('api:BusinessReports.PickingLotDifferences','api:BusinessReports.Financial')
        ) AS permission(operation, existing_operation)
        WHERE role."BaseRole" IN ('Admin','Operator') AND EXISTS (
            SELECT 1 FROM "SYS_ROLE_PERMISSION" AS existing
            WHERE existing."RoleId" = role."Id" AND existing."PermissionKey" = permission.existing_operation)
        ON CONFLICT ("RoleId","PermissionKey") DO NOTHING;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DELETE FROM "SYS_SCREEN_API_MAPPING" WHERE "ApiCode" IN (
            'api:WarehouseDocuments.PreviewPickingLotPrice','api:BusinessReports.PickingLotDifferences');
        DELETE FROM "SYS_ROLE_PERMISSION" WHERE "PermissionKey" IN (
            'api:WarehouseDocuments.PreviewPickingLotPrice','api:BusinessReports.PickingLotDifferences');
        """);
}
