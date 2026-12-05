using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FSCM.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddComplaintAndRefundBusinessCodes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Code",
                table: "RECEIPT_DISCREPANCY",
                type: "character varying(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Code",
                table: "MANUAL_REFUND",
                type: "character varying(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_RECEIPT_DISCREPANCY_Code",
                table: "RECEIPT_DISCREPANCY",
                column: "Code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MANUAL_REFUND_Code",
                table: "MANUAL_REFUND",
                column: "Code",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_RECEIPT_DISCREPANCY_Code",
                table: "RECEIPT_DISCREPANCY");

            migrationBuilder.DropIndex(
                name: "IX_MANUAL_REFUND_Code",
                table: "MANUAL_REFUND");

            migrationBuilder.DropColumn(
                name: "Code",
                table: "RECEIPT_DISCREPANCY");

            migrationBuilder.DropColumn(
                name: "Code",
                table: "MANUAL_REFUND");
        }
    }
}
