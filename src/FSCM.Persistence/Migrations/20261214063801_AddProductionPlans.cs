using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FSCM.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddProductionPlans : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "PRODUCTION_PLAN",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Period = table.Column<string>(type: "text", nullable: false),
                    StartDate = table.Column<DateOnly>(type: "date", nullable: false),
                    EndDate = table.Column<DateOnly>(type: "date", nullable: false),
                    HistoryStart = table.Column<DateOnly>(type: "date", nullable: false),
                    HistoryEnd = table.Column<DateOnly>(type: "date", nullable: false),
                    Revision = table.Column<int>(type: "integer", nullable: false),
                    Status = table.Column<string>(type: "text", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedBy = table.Column<string>(type: "text", nullable: false),
                    ReviewedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    ReviewedBy = table.Column<string>(type: "text", nullable: true),
                    ReviewedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    RejectionReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    SkuCount = table.Column<int>(type: "integer", nullable: false),
                    WarehouseCount = table.Column<int>(type: "integer", nullable: false),
                    PlannedCartons = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PRODUCTION_PLAN", x => x.Id);
                    table.CheckConstraint("CK_PRODUCTION_PLAN_Period", "\"Period\" IN ('month', 'year')");
                    table.CheckConstraint("CK_PRODUCTION_PLAN_Status", "\"Status\" IN ('Pending', 'Published', 'Superseded', 'Rejected')");
                });

            migrationBuilder.CreateTable(
                name: "PRODUCTION_PLAN_LINE",
                columns: table => new
                {
                    PlanId = table.Column<Guid>(type: "uuid", nullable: false),
                    Month = table.Column<DateOnly>(type: "date", nullable: false),
                    ProductId = table.Column<Guid>(type: "uuid", nullable: false),
                    WarehouseId = table.Column<Guid>(type: "uuid", nullable: false),
                    HistoryMonth = table.Column<DateOnly>(type: "date", nullable: false),
                    Sku = table.Column<string>(type: "text", nullable: false),
                    ProductName = table.Column<string>(type: "text", nullable: false),
                    WarehouseCode = table.Column<string>(type: "text", nullable: false),
                    WarehouseName = table.Column<string>(type: "text", nullable: false),
                    OrderCount = table.Column<int>(type: "integer", nullable: false),
                    OrderedCartons = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    SuggestedCartons = table.Column<int>(type: "integer", nullable: false),
                    PlannedCartons = table.Column<int>(type: "integer", nullable: false),
                    PreviousCartons = table.Column<int>(type: "integer", nullable: true),
                    DailyCartons = table.Column<int[]>(type: "integer[]", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PRODUCTION_PLAN_LINE", x => new { x.PlanId, x.Month, x.ProductId, x.WarehouseId });
                    table.CheckConstraint("CK_PRODUCTION_PLAN_LINE_Quantities", "\"PlannedCartons\" >= 0 AND \"OrderedCartons\" >= 0 AND \"OrderCount\" >= 0 AND \"SuggestedCartons\" >= 0");
                    table.ForeignKey(
                        name: "FK_PRODUCTION_PLAN_LINE_PRODUCTION_PLAN_PlanId",
                        column: x => x.PlanId,
                        principalTable: "PRODUCTION_PLAN",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PRODUCTION_PLAN_StartDate_Period_Revision",
                table: "PRODUCTION_PLAN",
                columns: new[] { "StartDate", "Period", "Revision" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PRODUCTION_PLAN_StartDate_Period_Status",
                table: "PRODUCTION_PLAN",
                columns: new[] { "StartDate", "Period", "Status" },
                unique: true,
                filter: "\"Status\" IN ('Pending', 'Published')");

            migrationBuilder.Sql("""
                INSERT INTO "SYSTEM_CONFIGURATION"
                  ("Id", "ConfigKey", "ConfigValue", "Description", "ValueType", "Version", "IsActive",
                   "UpdatedByUserId", "EffectiveFrom", "CreatedAt", "UpdatedAt")
                SELECT gen_random_uuid(), 'jobs.production_planning', '{"enabled":true,"period":"month"}'::jsonb,
                    'Tự động lập kế hoạch sản xuất theo tháng hoặc năm', 'object', 1, TRUE, NULL, now(), now(), now()
                WHERE NOT EXISTS (SELECT 1 FROM "SYSTEM_CONFIGURATION" WHERE "ConfigKey" = 'jobs.production_planning');

                INSERT INTO "SYS_SCREEN_API_MAPPING" ("BusinessRole", "ApiCode", "ScreenCode")
                SELECT profile, 'api:ProductionPlans.' || action, 'production-plans'
                FROM unnest(ARRAY['Admin','Operator']) AS profile
                CROSS JOIN unnest(ARRAY['List','Get','Generate','Adjust','Approve','Reject']) AS action
                WHERE profile = 'Admin' OR action NOT IN ('Approve', 'Reject')
                ON CONFLICT DO NOTHING;

                INSERT INTO "SYS_ROLE_PERMISSION" ("Id", "RoleId", "PermissionKey", "CreatedAt")
                SELECT gen_random_uuid(), roles."Id", grants.permission, now()
                FROM "SYS_ROLE" roles
                JOIN (
                    SELECT "BusinessRole", "ApiCode" AS permission FROM "SYS_SCREEN_API_MAPPING"
                    WHERE "ScreenCode" = 'production-plans'
                    UNION SELECT 'Admin', 'production-plans'
                    UNION SELECT 'Operator', 'production-plans'
                ) grants ON grants."BusinessRole" = roles."Code"
                WHERE roles."IsSystem" AND roles."Code" IN ('Admin','Operator')
                ON CONFLICT DO NOTHING;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$
                BEGIN
                    IF EXISTS (SELECT 1 FROM "PRODUCTION_PLAN") THEN
                        RAISE EXCEPTION 'Archive production plan history before reverting its schema.';
                    END IF;
                END $$;
                DELETE FROM "SYSTEM_CONFIGURATION" WHERE "ConfigKey" = 'jobs.production_planning';
                DELETE FROM "SYS_ROLE_PERMISSION" WHERE "PermissionKey" = 'production-plans'
                    OR "PermissionKey" LIKE 'api:ProductionPlans.%';
                DELETE FROM "SYS_SCREEN_API_MAPPING" WHERE "ScreenCode" = 'production-plans';
                """);

            migrationBuilder.DropTable(
                name: "PRODUCTION_PLAN_LINE");

            migrationBuilder.DropTable(
                name: "PRODUCTION_PLAN");
        }
    }
}
