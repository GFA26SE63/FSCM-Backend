using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FSCM.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RemoveRetailerClassifications : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_RETAILER_StoreSizeCategory",
                table: "RETAILER");

            migrationBuilder.DropColumn(
                name: "PotentialScore",
                table: "RETAILER");

            migrationBuilder.DropColumn(
                name: "PotentialStatus",
                table: "RETAILER");

            migrationBuilder.DropColumn(
                name: "StoreSizeCategory",
                table: "RETAILER");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder) =>
            throw new NotSupportedException("Retailer classification removal is forward-only.");
    }
}
