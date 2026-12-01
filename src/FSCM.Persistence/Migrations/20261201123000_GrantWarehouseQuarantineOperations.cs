using FSCM.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace FSCM.Persistence.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261201123000_GrantWarehouseQuarantineOperations")]
public sealed class GrantWarehouseQuarantineOperations : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        INSERT INTO "SYS_SCREEN_API_MAPPING" ("BusinessRole","ApiCode","ScreenCode")
        SELECT profile, operation, screen
        FROM unnest(ARRAY['Admin','Operator','WarehouseKeeper','SalesManager','Sales','Retailer']) AS profile
        CROSS JOIN unnest(ARRAY['warehouse-inbound','warehouse-outbound','warehouse-transfers']) AS screen
        CROSS JOIN unnest(ARRAY[
            'api:WarehouseDocuments.ListDocumentQuarantine',
            'api:WarehouseDocuments.ResolveDocumentQuarantine']) AS operation
        WHERE profile = 'Admin' OR operation = 'api:WarehouseDocuments.ListDocumentQuarantine'
        ON CONFLICT ("BusinessRole","ApiCode","ScreenCode") DO NOTHING;

        INSERT INTO "SYS_ROLE_PERMISSION" ("Id","RoleId","PermissionKey","CreatedAt")
        SELECT gen_random_uuid(), role."Id", permission.operation, now()
        FROM "SYS_ROLE" AS role
        JOIN (VALUES
            ('Admin','api:WarehouseDocuments.ListDocumentQuarantine'),
            ('Admin','api:WarehouseDocuments.ResolveDocumentQuarantine'),
            ('WarehouseKeeper','api:WarehouseDocuments.ListDocumentQuarantine')
        ) AS permission(profile, operation) ON role."Code" = permission.profile
        WHERE role."IsSystem" AND EXISTS (
            SELECT 1 FROM "SYS_ROLE_PERMISSION" AS existing
            WHERE existing."RoleId" = role."Id" AND existing."PermissionKey" = 'api:WarehouseDocuments.Get')
        ON CONFLICT ("RoleId","PermissionKey") DO NOTHING;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DELETE FROM "SYS_SCREEN_API_MAPPING" WHERE "ApiCode" IN (
            'api:WarehouseDocuments.ListDocumentQuarantine','api:WarehouseDocuments.ResolveDocumentQuarantine');
        DELETE FROM "SYS_ROLE_PERMISSION" WHERE "PermissionKey" IN (
            'api:WarehouseDocuments.ListDocumentQuarantine','api:WarehouseDocuments.ResolveDocumentQuarantine');
        """);
}
