using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FSCM.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddMonthlySalesKpis : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                INSERT INTO "SYS_SCREEN_API_MAPPING" ("BusinessRole", "ApiCode", "ScreenCode")
                SELECT role, api, screen
                FROM (VALUES
                    ('Admin'), ('Operator'), ('SalesManager')
                ) AS roles(role)
                CROSS JOIN (VALUES
                    ('api:Reports.MonthlySalesKpis', 'kpi'),
                    ('api:Reports.MonthlySalesKpis', 'dashboard'),
                    ('api:Reports.SetMonthlySalesGoal', 'kpi'),
                    ('api:Reports.SetMonthlySalesGoal', 'dashboard'),
                    ('api:TerritoryAssignments.GetRetailerSalesOwner', 'retailers'),
                    ('api:TerritoryAssignments.GetRetailerSalesOwner', 'regions'),
                    ('api:TerritoryAssignments.SetRetailerSalesOwner', 'retailers'),
                    ('api:TerritoryAssignments.SetRetailerSalesOwner', 'regions')
                ) AS operations(api, screen)
                WHERE role <> 'Operator' OR api = 'api:Reports.MonthlySalesKpis'
                UNION ALL SELECT 'Sales', 'api:Reports.MonthlySalesKpis', 'mobile-sales-kpi'
                ON CONFLICT DO NOTHING;

                INSERT INTO "SYS_ROLE_PERMISSION" ("Id", "RoleId", "PermissionKey", "CreatedAt")
                SELECT gen_random_uuid(), mapped."RoleId", mapped."ApiCode", NOW()
                FROM (
                    SELECT DISTINCT role."Id" AS "RoleId", m."ApiCode"
                    FROM "SYS_ROLE" role
                    JOIN "SYS_SCREEN_API_MAPPING" m ON m."BusinessRole" = role."BaseRole"
                    JOIN "SYS_ROLE_PERMISSION" screen ON screen."RoleId" = role."Id" AND screen."PermissionKey" = m."ScreenCode"
                    WHERE m."ApiCode" IN ('api:Reports.MonthlySalesKpis', 'api:Reports.SetMonthlySalesGoal',
                        'api:TerritoryAssignments.GetRetailerSalesOwner', 'api:TerritoryAssignments.SetRetailerSalesOwner')
                ) mapped
                ON CONFLICT ("RoleId", "PermissionKey") DO NOTHING;
                """);

            migrationBuilder.AddColumn<Guid>(
                name: "ResponsibleSalesGroupIdAtOrder",
                table: "SALES_ORDER",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ResponsibleSalesUserIdAtOrder",
                table: "SALES_ORDER",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ResponsibleSalesUserId",
                table: "RETAILER_SALES_ASSIGNMENT",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "MONTHLY_SALES_TARGET",
                columns: table => new
                {
                    Month = table.Column<DateOnly>(type: "date", nullable: false),
                    SalesGroupId = table.Column<Guid>(type: "uuid", nullable: false),
                    SalesUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    RevenueTarget = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    ApprovedRetailerTarget = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MONTHLY_SALES_TARGET", x => new { x.Month, x.SalesGroupId, x.SalesUserId });
                    table.ForeignKey(
                        name: "FK_MONTHLY_SALES_TARGET_SALES_GROUP_SalesGroupId",
                        column: x => x.SalesGroupId,
                        principalTable: "SALES_GROUP",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_MONTHLY_SALES_TARGET_USER_ACCOUNT_SalesUserId",
                        column: x => x.SalesUserId,
                        principalTable: "USER_ACCOUNT",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SALES_ORDER_ResponsibleSalesUserIdAtOrder",
                table: "SALES_ORDER",
                column: "ResponsibleSalesUserIdAtOrder");

            migrationBuilder.CreateIndex(
                name: "IX_RETAILER_SALES_ASSIGNMENT_ResponsibleSalesUserId",
                table: "RETAILER_SALES_ASSIGNMENT",
                column: "ResponsibleSalesUserId");

            migrationBuilder.CreateIndex(
                name: "IX_MONTHLY_SALES_TARGET_SalesGroupId",
                table: "MONTHLY_SALES_TARGET",
                column: "SalesGroupId");

            migrationBuilder.CreateIndex(
                name: "IX_MONTHLY_SALES_TARGET_SalesUserId",
                table: "MONTHLY_SALES_TARGET",
                column: "SalesUserId");

            migrationBuilder.AddForeignKey(
                name: "FK_RETAILER_SALES_ASSIGNMENT_USER_ACCOUNT_ResponsibleSalesUser~",
                table: "RETAILER_SALES_ASSIGNMENT",
                column: "ResponsibleSalesUserId",
                principalTable: "USER_ACCOUNT",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_SALES_ORDER_USER_ACCOUNT_ResponsibleSalesUserIdAtOrder",
                table: "SALES_ORDER",
                column: "ResponsibleSalesUserIdAtOrder",
                principalTable: "USER_ACCOUNT",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DELETE FROM "SYS_ROLE_PERMISSION" WHERE "PermissionKey" IN (
                    'api:Reports.MonthlySalesKpis', 'api:Reports.SetMonthlySalesGoal',
                    'api:TerritoryAssignments.GetRetailerSalesOwner', 'api:TerritoryAssignments.SetRetailerSalesOwner');
                DELETE FROM "SYS_SCREEN_API_MAPPING" WHERE "ApiCode" IN (
                    'api:Reports.MonthlySalesKpis', 'api:Reports.SetMonthlySalesGoal',
                    'api:TerritoryAssignments.GetRetailerSalesOwner', 'api:TerritoryAssignments.SetRetailerSalesOwner');
                """);

            migrationBuilder.DropForeignKey(
                name: "FK_RETAILER_SALES_ASSIGNMENT_USER_ACCOUNT_ResponsibleSalesUser~",
                table: "RETAILER_SALES_ASSIGNMENT");

            migrationBuilder.DropForeignKey(
                name: "FK_SALES_ORDER_USER_ACCOUNT_ResponsibleSalesUserIdAtOrder",
                table: "SALES_ORDER");

            migrationBuilder.DropTable(
                name: "MONTHLY_SALES_TARGET");

            migrationBuilder.DropIndex(
                name: "IX_SALES_ORDER_ResponsibleSalesUserIdAtOrder",
                table: "SALES_ORDER");

            migrationBuilder.DropIndex(
                name: "IX_RETAILER_SALES_ASSIGNMENT_ResponsibleSalesUserId",
                table: "RETAILER_SALES_ASSIGNMENT");

            migrationBuilder.DropColumn(
                name: "ResponsibleSalesGroupIdAtOrder",
                table: "SALES_ORDER");

            migrationBuilder.DropColumn(
                name: "ResponsibleSalesUserIdAtOrder",
                table: "SALES_ORDER");

            migrationBuilder.DropColumn(
                name: "ResponsibleSalesUserId",
                table: "RETAILER_SALES_ASSIGNMENT");
        }
    }
}
