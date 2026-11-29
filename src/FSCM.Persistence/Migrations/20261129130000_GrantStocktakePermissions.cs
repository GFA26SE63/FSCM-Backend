using FSCM.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace FSCM.Persistence.Migrations;

/// <summary>Additive stocktake defaults for built-in roles; existing grants are never replaced.</summary>
[DbContext(typeof(AppDbContext))]
[Migration("20261129130000_GrantStocktakePermissions")]
public sealed class GrantStocktakePermissions : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
-- Counting dependencies can be selected for any data-scope profile. Initial review
-- mappings remain Admin-only so ordinary warehouse role saves cannot grant review.
INSERT INTO "SYS_SCREEN_API_MAPPING" ("BusinessRole","ApiCode","ScreenCode")
SELECT profile,operation,'stocktakes'
FROM unnest(ARRAY['Admin','Operator','WarehouseKeeper','SalesManager','Sales','Retailer']) AS profile
CROSS JOIN unnest(ARRAY[
    'api:Stocktakes.List','api:Stocktakes.Warehouses','api:Stocktakes.Candidates',
    'api:Stocktakes.Get','api:Stocktakes.Create','api:Stocktakes.SaveCounts',
    'api:Stocktakes.Submit','api:Stocktakes.Refresh','api:Stocktakes.Cancel'
]) AS operation
ON CONFLICT ("BusinessRole","ApiCode","ScreenCode") DO NOTHING;

INSERT INTO "SYS_SCREEN_API_MAPPING" ("BusinessRole","ApiCode","ScreenCode") VALUES
('Admin','api:Stocktakes.Approve','stocktakes'),
('Admin','api:Stocktakes.Reject','stocktakes')
ON CONFLICT ("BusinessRole","ApiCode","ScreenCode") DO NOTHING;

-- Match built-ins by identity, not BaseRole: custom WarehouseKeeper profiles must
-- not receive a screen or API permission merely because they share data scope.
INSERT INTO "SYS_ROLE_PERMISSION" ("Id","RoleId","PermissionKey","CreatedAt")
SELECT gen_random_uuid(),r."Id",permission,now()
FROM "SYS_ROLE" r
CROSS JOIN unnest(ARRAY[
    'stocktakes','api:Stocktakes.List','api:Stocktakes.Warehouses','api:Stocktakes.Candidates',
    'api:Stocktakes.Get','api:Stocktakes.Create','api:Stocktakes.SaveCounts',
    'api:Stocktakes.Submit','api:Stocktakes.Refresh','api:Stocktakes.Cancel'
]) AS permission
WHERE r."IsSystem" AND r."Code" IN ('Admin','WarehouseKeeper')
ON CONFLICT ("RoleId","PermissionKey") DO NOTHING;

INSERT INTO "SYS_ROLE_PERMISSION" ("Id","RoleId","PermissionKey","CreatedAt")
SELECT gen_random_uuid(),r."Id",permission,now()
FROM "SYS_ROLE" r
CROSS JOIN unnest(ARRAY['api:Stocktakes.Approve','api:Stocktakes.Reject']) AS permission
WHERE r."IsSystem" AND r."Code"='Admin'
ON CONFLICT ("RoleId","PermissionKey") DO NOTHING;
""");

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Stocktake permission provisioning is forward-only to preserve subsequent role edits.");
}
