using FSCM.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace FSCM.Persistence.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261130120000_MapRetailerGiftReceiptConfirmation")]
public sealed class MapRetailerGiftReceiptConfirmation : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
DELETE FROM "SYS_SCREEN_API_MAPPING"
WHERE "ApiCode" = 'api:LoyaltyRedemptionWorkflow.Complete';

-- Keep the same screen dependency across business profiles. The endpoint and
-- ownership check enforce the retailer-only business action.
INSERT INTO "SYS_SCREEN_API_MAPPING" ("BusinessRole", "ApiCode", "ScreenCode")
SELECT profile, 'api:LoyaltyRedemptionWorkflow.Complete', 'mobile-rt-gifts'
FROM unnest(ARRAY['Admin','Operator','WarehouseKeeper','SalesManager','Sales','Retailer']) AS profile
ON CONFLICT DO NOTHING;

DELETE FROM "SYS_ROLE_PERMISSION" p
USING "SYS_ROLE" r
WHERE p."RoleId" = r."Id" AND r."BaseRole" <> 'Retailer'
  AND p."PermissionKey" = 'api:LoyaltyRedemptionWorkflow.Complete';

INSERT INTO "SYS_ROLE_PERMISSION" ("Id", "RoleId", "PermissionKey", "CreatedAt")
SELECT gen_random_uuid(), r."Id", 'api:LoyaltyRedemptionWorkflow.Complete', now()
FROM "SYS_ROLE" r
WHERE r."BaseRole" = 'Retailer'
  AND EXISTS (SELECT 1 FROM "SYS_ROLE_PERMISSION" p
      WHERE p."RoleId" = r."Id" AND p."PermissionKey" = 'mobile-rt-gifts')
  AND NOT EXISTS (SELECT 1 FROM "SYS_ROLE_PERMISSION" p
      WHERE p."RoleId" = r."Id" AND p."PermissionKey" = 'api:LoyaltyRedemptionWorkflow.Complete');
""");

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Permission changes are forward-only; restore grants explicitly if reverting this workflow.");
}
