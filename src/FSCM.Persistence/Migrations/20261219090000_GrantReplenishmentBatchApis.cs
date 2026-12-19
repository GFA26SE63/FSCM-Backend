using FSCM.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FSCM.Persistence.Migrations;

/// <summary>Cấp quyền API danh sách ca thiếu hàng và tạo yêu cầu sản xuất bù theo lô cho DB đã có.</summary>
[DbContext(typeof(AppDbContext))]
[Migration("20261219090000_GrantReplenishmentBatchApis")]
public sealed class GrantReplenishmentBatchApis : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        INSERT INTO "SYS_SCREEN_API_MAPPING" ("BusinessRole", "ApiCode", "ScreenCode")
        SELECT role, 'api:ReplenishmentRequests.' || action, 'warehouse-replenishment'
        FROM unnest(ARRAY['Admin','Operator','WarehouseKeeper']) role
        CROSS JOIN unnest(ARRAY['Shortages','CreateBatch']) action
        ON CONFLICT DO NOTHING;

        INSERT INTO "SYS_ROLE_PERMISSION" ("Id", "RoleId", "PermissionKey", "CreatedAt")
        SELECT gen_random_uuid(), r."Id", 'api:ReplenishmentRequests.' || action, now()
        FROM "SYS_ROLE" r
        CROSS JOIN unnest(ARRAY['Shortages','CreateBatch']) action
        WHERE r."IsSystem" = TRUE AND r."BaseRole" IN ('Admin','Operator','WarehouseKeeper')
        ON CONFLICT DO NOTHING;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DELETE FROM "SYS_ROLE_PERMISSION" WHERE "PermissionKey" IN ('api:ReplenishmentRequests.Shortages','api:ReplenishmentRequests.CreateBatch');
        DELETE FROM "SYS_SCREEN_API_MAPPING" WHERE "ApiCode" IN ('api:ReplenishmentRequests.Shortages','api:ReplenishmentRequests.CreateBatch');
        """);
}
