using FSCM.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FSCM.Persistence.Migrations;

/// <summary>Cho Retailer rút/hủy đơn của chính mình (Orders.Cancel) trên DB đã có; kiểm tra sở hữu vẫn nằm trong OrderService.CancelAsync.</summary>
[DbContext(typeof(AppDbContext))]
[Migration("20261219100000_GrantRetailerOrdersCancel")]
public sealed class GrantRetailerOrdersCancel : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        INSERT INTO "SYS_SCREEN_API_MAPPING" ("BusinessRole", "ApiCode", "ScreenCode")
        VALUES ('Retailer', 'api:Orders.Cancel', 'mobile-rt-orders')
        ON CONFLICT DO NOTHING;

        INSERT INTO "SYS_ROLE_PERMISSION" ("Id", "RoleId", "PermissionKey", "CreatedAt")
        SELECT gen_random_uuid(), r."Id", 'api:Orders.Cancel', now()
        FROM "SYS_ROLE" r
        WHERE r."IsSystem" = TRUE AND r."BaseRole" = 'Retailer'
        AND NOT EXISTS (SELECT 1 FROM "SYS_ROLE_PERMISSION" p WHERE p."RoleId" = r."Id" AND p."PermissionKey" = 'api:Orders.Cancel');
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DELETE FROM "SYS_ROLE_PERMISSION" p USING "SYS_ROLE" r
        WHERE p."RoleId" = r."Id" AND r."BaseRole" = 'Retailer' AND p."PermissionKey" = 'api:Orders.Cancel';
        DELETE FROM "SYS_SCREEN_API_MAPPING" WHERE "BusinessRole" = 'Retailer' AND "ApiCode" = 'api:Orders.Cancel';
        """);
}
