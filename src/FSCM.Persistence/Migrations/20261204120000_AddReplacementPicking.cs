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
                ('api:WarehouseDocuments.CollectionPhoto','warehouse-inbound'),
                ('api:WarehouseDocuments.ListReturns','mobile-wk-operations'),
                ('api:WarehouseDocuments.InspectReturn','mobile-wk-operations'),
                ('api:WarehouseDocuments.PostReturn','mobile-wk-operations'),
                ('api:WarehouseDocuments.ListReplacementIssues','mobile-wk-picking'),
                ('api:WarehouseDocuments.IssueReplacement','mobile-wk-picking'),
                ('api:WarehouseDocuments.SaveReplacementPicking','mobile-wk-picking'),
                ('api:WarehouseDocuments.SaveReplacementPicking','warehouse-outbound')
            ) AS permissions(operation, screen)
            ON CONFLICT ("BusinessRole","ApiCode","ScreenCode") DO NOTHING;

            INSERT INTO "SYS_SCREEN_API_MAPPING" ("BusinessRole","ApiCode","ScreenCode")
            VALUES ('Operator','api:WarehouseDocuments.CollectionPhoto','complaints')
            ON CONFLICT ("BusinessRole","ApiCode","ScreenCode") DO NOTHING;

            INSERT INTO "SYS_ROLE_PERMISSION" ("Id","RoleId","PermissionKey","CreatedAt")
            SELECT DISTINCT ON (existing."RoleId", operations.added)
                gen_random_uuid(), existing."RoleId", operations.added, now()
            FROM "SYS_ROLE_PERMISSION" AS existing
            JOIN (VALUES
                ('api:WarehouseDocuments.IssueReplacement','api:WarehouseDocuments.SaveReplacementPicking'),
                ('api:WarehouseDocuments.CollectReturn','api:WarehouseDocuments.CollectionPhoto'),
                ('api:WarehouseDocuments.ListReturns','api:WarehouseDocuments.CollectionPhoto')
            ) AS operations(previous, added) ON existing."PermissionKey" = operations.previous
            ON CONFLICT ("RoleId","PermissionKey") DO NOTHING;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DELETE FROM "SYS_ROLE_PERMISSION" WHERE "PermissionKey" IN
                ('api:WarehouseDocuments.SaveReplacementPicking','api:WarehouseDocuments.CollectionPhoto');
            DELETE FROM "SYS_SCREEN_API_MAPPING" WHERE "ApiCode" = 'api:WarehouseDocuments.CollectionPhoto';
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
