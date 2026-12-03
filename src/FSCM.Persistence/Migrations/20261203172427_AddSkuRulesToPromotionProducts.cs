using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FSCM.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddSkuRulesToPromotionProducts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "DiscountPercent",
                table: "PROMOTION_PRODUCT",
                type: "numeric(5,2)",
                precision: 5,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "MinimumQuantity",
                table: "PROMOTION_PRODUCT",
                type: "numeric(18,3)",
                precision: 18,
                scale: 3,
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_PROMOTION_PRODUCT_Rule",
                table: "PROMOTION_PRODUCT",
                sql: "(\"MinimumQuantity\" IS NULL AND \"DiscountPercent\" IS NULL) OR (\"MinimumQuantity\" IS NOT NULL AND \"DiscountPercent\" IS NOT NULL AND \"MinimumQuantity\" >= 1 AND \"MinimumQuantity\" = trunc(\"MinimumQuantity\") AND \"DiscountPercent\" BETWEEN 1 AND 100)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_PROMOTION_PRODUCT_Rule",
                table: "PROMOTION_PRODUCT");

            migrationBuilder.DropColumn(
                name: "DiscountPercent",
                table: "PROMOTION_PRODUCT");

            migrationBuilder.DropColumn(
                name: "MinimumQuantity",
                table: "PROMOTION_PRODUCT");
        }
    }
}
