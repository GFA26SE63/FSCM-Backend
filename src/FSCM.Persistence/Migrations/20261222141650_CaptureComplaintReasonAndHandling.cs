using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FSCM.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CaptureComplaintReasonAndHandling : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ReasonCode",
                table: "RECEIPT_DISCREPANCY",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ReasonName",
                table: "RECEIPT_DISCREPANCY",
                type: "character varying(150)",
                maxLength: 150,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RequestedHandling",
                table: "RECEIPT_DISCREPANCY",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RequestedHandlingName",
                table: "RECEIPT_DISCREPANCY",
                type: "character varying(150)",
                maxLength: 150,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ReasonCode",
                table: "RECEIPT_DISCREPANCY");

            migrationBuilder.DropColumn(
                name: "ReasonName",
                table: "RECEIPT_DISCREPANCY");

            migrationBuilder.DropColumn(
                name: "RequestedHandling",
                table: "RECEIPT_DISCREPANCY");

            migrationBuilder.DropColumn(
                name: "RequestedHandlingName",
                table: "RECEIPT_DISCREPANCY");
        }
    }
}
