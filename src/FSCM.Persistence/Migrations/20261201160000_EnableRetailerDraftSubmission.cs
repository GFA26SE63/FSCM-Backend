using FSCM.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace FSCM.Persistence.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261201160000_EnableRetailerDraftSubmission")]
public sealed class EnableRetailerDraftSubmission : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
INSERT INTO "SYS_SCREEN_API_MAPPING" ("BusinessRole","ApiCode","ScreenCode") VALUES
('Retailer','api:Orders.SubmitOffline','mobile-rt-order-create'),
('Retailer','api:Orders.ReviseShortage','mobile-rt-order-create'),
('Sales','api:Orders.ReviseShortage','mobile-sales-order-create')
ON CONFLICT DO NOTHING;

INSERT INTO "SYS_ROLE_PERMISSION" ("Id","RoleId","PermissionKey","CreatedAt")
SELECT gen_random_uuid(),r."Id",m."ApiCode",now()
FROM "SYS_ROLE" r
JOIN "SYS_SCREEN_API_MAPPING" m ON m."BusinessRole"=r."BaseRole"
WHERE m."ApiCode" IN ('api:Orders.SubmitOffline','api:Orders.ReviseShortage')
 AND m."BusinessRole" IN ('Sales','Retailer')
 AND m."ScreenCode" IN ('mobile-rt-order-create','mobile-sales-order-create')
 AND EXISTS (SELECT 1 FROM "SYS_ROLE_PERMISSION" s WHERE s."RoleId"=r."Id" AND s."PermissionKey"=m."ScreenCode")
 AND NOT EXISTS (SELECT 1 FROM "SYS_ROLE_PERMISSION" p WHERE p."RoleId"=r."Id" AND p."PermissionKey"=m."ApiCode")
GROUP BY r."Id",m."ApiCode";
""");

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Permission mappings are forward-only.");
}
