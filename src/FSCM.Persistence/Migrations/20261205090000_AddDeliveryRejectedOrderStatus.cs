using FSCM.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace FSCM.Persistence.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261205090000_AddDeliveryRejectedOrderStatus")]
public sealed class AddDeliveryRejectedOrderStatus : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => SetUpperBound(migrationBuilder, 15);

    // Rows already holding DeliveryRejected make the rollback fail instead of being rewritten.
    protected override void Down(MigrationBuilder migrationBuilder) => SetUpperBound(migrationBuilder, 14);

    private static void SetUpperBound(MigrationBuilder migrationBuilder, int upperBound)
    {
        migrationBuilder.DropCheckConstraint("CK_SALES_ORDER_Status", "SALES_ORDER");
        migrationBuilder.AddCheckConstraint("CK_SALES_ORDER_Status", "SALES_ORDER",
            $"\"Status\" BETWEEN 0 AND {upperBound}");
    }
}
