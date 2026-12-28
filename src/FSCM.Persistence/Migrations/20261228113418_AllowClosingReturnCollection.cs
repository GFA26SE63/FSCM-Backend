using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FSCM.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AllowClosingReturnCollection : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Permission rows only. Closing a collection is reserved for administrators.
            migrationBuilder.Sql("""
                INSERT INTO "SYS_SCREEN_API_MAPPING" ("BusinessRole", "ApiCode", "ScreenCode")
                SELECT profile, 'api:WarehouseDocuments.CloseReturnCollection', screen
                FROM unnest(ARRAY['Admin','Operator','WarehouseKeeper','SalesManager','Sales','Retailer']) AS profile
                CROSS JOIN unnest(ARRAY['warehouse-inbound','complaints']) AS screen
                ON CONFLICT DO NOTHING;

                INSERT INTO "SYS_ROLE_PERMISSION" ("Id", "RoleId", "PermissionKey", "CreatedAt")
                SELECT gen_random_uuid(), "Id", 'api:WarehouseDocuments.CloseReturnCollection', now()
                FROM "SYS_ROLE"
                WHERE "IsSystem" AND "Code" = 'Admin'
                ON CONFLICT DO NOTHING;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DELETE FROM "SYS_ROLE_PERMISSION" WHERE "PermissionKey" = 'api:WarehouseDocuments.CloseReturnCollection';
                DELETE FROM "SYS_SCREEN_API_MAPPING" WHERE "ApiCode" = 'api:WarehouseDocuments.CloseReturnCollection';
                """);
        }
    }
}
