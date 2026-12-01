using FSCM.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace FSCM.Persistence.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261201093000_MapPickingShortageOperations")]
public sealed class MapPickingShortageOperations : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        INSERT INTO "SYS_SCREEN_API_MAPPING" ("BusinessRole","ApiCode","ScreenCode")
        SELECT profile, operation, screen
        FROM unnest(ARRAY['Admin','Operator','WarehouseKeeper','SalesManager','Sales','Retailer']) AS profile
        CROSS JOIN (VALUES
            ('api:WarehouseDocuments.ReportPickingShortage','warehouse-outbound'),
            ('api:WarehouseDocuments.ListPickingShortages','readiness'),
            ('api:WarehouseDocuments.ListPickingShortages','warehouse-outbound'),
            ('api:WarehouseDocuments.AcknowledgePickingShortage','readiness'),
            ('api:WarehouseDocuments.AcknowledgePickingShortage','warehouse-outbound'),
            ('api:WarehouseDocuments.ProposePickingLot','readiness'),
            ('api:WarehouseDocuments.ProposePickingLot','warehouse-outbound')
        ) AS permissions(operation, screen)
        ON CONFLICT ("BusinessRole","ApiCode","ScreenCode") DO NOTHING;

        INSERT INTO "SYS_ROLE_PERMISSION" ("Id","RoleId","PermissionKey","CreatedAt")
        SELECT gen_random_uuid(), role."Id", operation, now()
        FROM "SYS_ROLE" role
        JOIN (VALUES
            ('WarehouseKeeper','api:WarehouseDocuments.ReportPickingShortage'),
            ('Operator','api:WarehouseDocuments.ListPickingShortages'),
            ('Operator','api:WarehouseDocuments.AcknowledgePickingShortage'),
            ('Admin','api:WarehouseDocuments.ReportPickingShortage'),
            ('Admin','api:WarehouseDocuments.ListPickingShortages'),
            ('Admin','api:WarehouseDocuments.AcknowledgePickingShortage'),
            ('Admin','api:WarehouseDocuments.ProposePickingLot'),
            ('Operator','api:WarehouseDocuments.ProposePickingLot'),
            ('Retailer','api:WarehouseDocuments.ListPickingLotOffers'),
            ('Retailer','api:WarehouseDocuments.DecidePickingLot')
        ) AS permissions(profile, operation) ON role."Code" = profile
        WHERE role."IsSystem"
        ON CONFLICT ("RoleId","PermissionKey") DO NOTHING;

        INSERT INTO "SYS_SCREEN_API_MAPPING" ("BusinessRole","ApiCode","ScreenCode")
        VALUES ('Retailer','api:WarehouseDocuments.ListPickingLotOffers','mobile-rt-orders'),
               ('Retailer','api:WarehouseDocuments.DecidePickingLot','mobile-rt-orders')
        ON CONFLICT ("BusinessRole","ApiCode","ScreenCode") DO NOTHING;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DELETE FROM "SYS_SCREEN_API_MAPPING" WHERE "ApiCode" IN (
            'api:WarehouseDocuments.ReportPickingShortage',
            'api:WarehouseDocuments.ListPickingShortages',
            'api:WarehouseDocuments.AcknowledgePickingShortage',
            'api:WarehouseDocuments.ProposePickingLot',
            'api:WarehouseDocuments.ListPickingLotOffers',
            'api:WarehouseDocuments.DecidePickingLot');
        DELETE FROM "SYS_ROLE_PERMISSION" WHERE "PermissionKey" IN (
            'api:WarehouseDocuments.ReportPickingShortage',
            'api:WarehouseDocuments.ListPickingShortages',
            'api:WarehouseDocuments.AcknowledgePickingShortage',
            'api:WarehouseDocuments.ProposePickingLot',
            'api:WarehouseDocuments.ListPickingLotOffers',
            'api:WarehouseDocuments.DecidePickingLot');
        """);
}
