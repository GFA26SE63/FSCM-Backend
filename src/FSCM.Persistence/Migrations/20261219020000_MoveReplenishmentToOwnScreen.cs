using FSCM.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FSCM.Persistence.Migrations
{
    /// <summary>
    /// Data only: replenishment requests get their own screen "Yêu cầu sản xuất bù hàng" (warehouse-replenishment)
    /// instead of sharing "complaints" and "warehouse-outbound". Down only removes the new rows; the API keys then
    /// have no screen mapping until AddReplenishmentRequests is re-seeded.
    /// </summary>
    [DbContext(typeof(AppDbContext))]
    [Migration("20261219020000_MoveReplenishmentToOwnScreen")]
    public partial class MoveReplenishmentToOwnScreen : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DELETE FROM "SYS_SCREEN_API_MAPPING" WHERE "ApiCode" LIKE 'api:ReplenishmentRequests.%';

                INSERT INTO "SYS_SCREEN_API_MAPPING" ("BusinessRole", "ApiCode", "ScreenCode")
                SELECT role, 'api:ReplenishmentRequests.' || action, 'warehouse-replenishment'
                FROM (VALUES
                    ('Create','Admin'), ('Create','Operator'), ('Create','WarehouseKeeper'),
                    ('List','Admin'), ('List','Operator'), ('List','SalesManager'), ('List','WarehouseKeeper'),
                    ('Cancel','Admin'), ('Cancel','Operator'), ('Cancel','SalesManager'), ('Cancel','WarehouseKeeper'),
                    ('Review','Admin'), ('Review','Operator'), ('Review','SalesManager')
                ) AS grants(action, role)
                ON CONFLICT DO NOTHING;

                INSERT INTO "SYS_ROLE_PERMISSION" ("Id", "RoleId", "PermissionKey", "CreatedAt")
                SELECT gen_random_uuid(), r."Id", 'warehouse-replenishment', now()
                FROM "SYS_ROLE" r
                WHERE r."IsSystem" = TRUE AND r."BaseRole" IN ('Admin', 'Operator', 'WarehouseKeeper')
                  AND NOT EXISTS (
                      SELECT 1 FROM "SYS_ROLE_PERMISSION" x
                      WHERE x."RoleId" = r."Id" AND x."PermissionKey" = 'warehouse-replenishment');
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DELETE FROM "SYS_ROLE_PERMISSION" WHERE "PermissionKey" = 'warehouse-replenishment';
                DELETE FROM "SYS_SCREEN_API_MAPPING" WHERE "ScreenCode" = 'warehouse-replenishment';
                """);
        }
    }
}
