using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FSCM.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddManualReplenishment : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<Guid>(
                name: "ReplacementCaseId",
                table: "REPLENISHMENT_REQUEST",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AddColumn<string>(
                name: "Reason",
                table: "REPLENISHMENT_REQUEST",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Source",
                table: "REPLENISHMENT_REQUEST",
                type: "character varying(10)",
                maxLength: 10,
                nullable: false,
                defaultValue: "Claim");

            // Quyền API cho DB đã có; screen warehouse-replenishment đã được cấp ở MoveReplenishmentToOwnScreen.
            migrationBuilder.Sql("""
                INSERT INTO "SYS_SCREEN_API_MAPPING" ("BusinessRole", "ApiCode", "ScreenCode")
                SELECT role, 'api:ReplenishmentRequests.' || action, 'warehouse-replenishment'
                FROM unnest(ARRAY['Admin','Operator','WarehouseKeeper']) role
                CROSS JOIN unnest(ARRAY['Options','CreateManual']) action
                ON CONFLICT DO NOTHING;

                INSERT INTO "SYS_ROLE_PERMISSION" ("Id", "RoleId", "PermissionKey", "CreatedAt")
                SELECT gen_random_uuid(), r."Id", 'api:ReplenishmentRequests.' || action, now()
                FROM "SYS_ROLE" r
                CROSS JOIN unnest(ARRAY['Options','CreateManual']) action
                WHERE r."IsSystem" = TRUE AND r."BaseRole" IN ('Admin','Operator','WarehouseKeeper')
                ON CONFLICT DO NOTHING;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DELETE FROM "SYS_ROLE_PERMISSION" WHERE "PermissionKey" IN ('api:ReplenishmentRequests.Options','api:ReplenishmentRequests.CreateManual');
                DELETE FROM "SYS_SCREEN_API_MAPPING" WHERE "ApiCode" IN ('api:ReplenishmentRequests.Options','api:ReplenishmentRequests.CreateManual');
                DELETE FROM "REPLENISHMENT_REQUEST" WHERE "ReplacementCaseId" IS NULL;
                """);

            migrationBuilder.DropColumn(name: "Reason", table: "REPLENISHMENT_REQUEST");
            migrationBuilder.DropColumn(name: "Source", table: "REPLENISHMENT_REQUEST");

            migrationBuilder.AlterColumn<Guid>(
                name: "ReplacementCaseId",
                table: "REPLENISHMENT_REQUEST",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);
        }
    }
}
