using FSCM.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace FSCM.Persistence.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261204120000_AddReplacementPicking")]
public sealed class AddReplacementPicking : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "PickedCartonsJson", table: "REPLACEMENT_CASE", type: "jsonb", nullable: false,
            defaultValueSql: "'[]'::jsonb");

        migrationBuilder.Sql("""
            INSERT INTO "SYS_SCREEN_API_MAPPING" ("BusinessRole","ApiCode","ScreenCode")
            SELECT 'WarehouseKeeper', operation, screen FROM (VALUES
                ('api:WarehouseDocuments.ListReturns','mobile-wk-operations'),
                ('api:WarehouseDocuments.InspectReturn','mobile-wk-operations'),
                ('api:WarehouseDocuments.PostReturn','mobile-wk-operations'),
                ('api:WarehouseDocuments.ListReplacementIssues','mobile-wk-picking'),
                ('api:WarehouseDocuments.IssueReplacement','mobile-wk-picking'),
                ('api:WarehouseDocuments.SaveReplacementPicking','mobile-wk-picking'),
                ('api:WarehouseDocuments.SaveReplacementPicking','warehouse-outbound')
            ) AS permissions(operation, screen)
            ON CONFLICT ("BusinessRole","ApiCode","ScreenCode") DO NOTHING;

            INSERT INTO "SYS_ROLE_PERMISSION" ("Id","RoleId","PermissionKey","CreatedAt")
            SELECT gen_random_uuid(), issue."RoleId", 'api:WarehouseDocuments.SaveReplacementPicking', now()
            FROM "SYS_ROLE_PERMISSION" AS issue
            WHERE issue."PermissionKey" = 'api:WarehouseDocuments.IssueReplacement'
            ON CONFLICT ("RoleId","PermissionKey") DO NOTHING;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DELETE FROM "SYS_ROLE_PERMISSION" WHERE "PermissionKey" = 'api:WarehouseDocuments.SaveReplacementPicking';
            DELETE FROM "SYS_SCREEN_API_MAPPING" WHERE "BusinessRole" = 'WarehouseKeeper' AND
                ("ApiCode" = 'api:WarehouseDocuments.SaveReplacementPicking' OR
                 ("ScreenCode" = 'mobile-wk-picking' AND "ApiCode" IN
                    ('api:WarehouseDocuments.ListReplacementIssues','api:WarehouseDocuments.IssueReplacement')) OR
                 ("ScreenCode" = 'mobile-wk-operations' AND "ApiCode" IN
                    ('api:WarehouseDocuments.ListReturns','api:WarehouseDocuments.InspectReturn','api:WarehouseDocuments.PostReturn')));
            """);
        migrationBuilder.DropColumn(name: "PickedCartonsJson", table: "REPLACEMENT_CASE");
    }
}
