using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FSCM.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ProductionPlanDateRange : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_PRODUCTION_PLAN_StartDate_Period_Revision",
                table: "PRODUCTION_PLAN");

            migrationBuilder.DropIndex(
                name: "IX_PRODUCTION_PLAN_StartDate_Period_Status",
                table: "PRODUCTION_PLAN");

            migrationBuilder.DropCheckConstraint(
                name: "CK_PRODUCTION_PLAN_Period",
                table: "PRODUCTION_PLAN");

            migrationBuilder.CreateIndex(
                name: "IX_PRODUCTION_PLAN_StartDate_EndDate_Period_Revision",
                table: "PRODUCTION_PLAN",
                columns: new[] { "StartDate", "EndDate", "Period", "Revision" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PRODUCTION_PLAN_StartDate_EndDate_Period_Status",
                table: "PRODUCTION_PLAN",
                columns: new[] { "StartDate", "EndDate", "Period", "Status" },
                unique: true,
                filter: "\"Status\" IN ('Pending', 'Published')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_PRODUCTION_PLAN_Period",
                table: "PRODUCTION_PLAN",
                sql: "\"Period\" IN ('month', 'year', 'range')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_PRODUCTION_PLAN_StartDate_EndDate_Period_Revision",
                table: "PRODUCTION_PLAN");

            migrationBuilder.DropIndex(
                name: "IX_PRODUCTION_PLAN_StartDate_EndDate_Period_Status",
                table: "PRODUCTION_PLAN");

            migrationBuilder.DropCheckConstraint(
                name: "CK_PRODUCTION_PLAN_Period",
                table: "PRODUCTION_PLAN");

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

            migrationBuilder.AddCheckConstraint(
                name: "CK_PRODUCTION_PLAN_Period",
                table: "PRODUCTION_PLAN",
                sql: "\"Period\" IN ('month', 'year')");
        }
    }
}
