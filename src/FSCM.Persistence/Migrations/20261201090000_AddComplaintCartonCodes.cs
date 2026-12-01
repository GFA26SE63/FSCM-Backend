using FSCM.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace FSCM.Persistence.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261201090000_AddComplaintCartonCodes")]
public sealed class AddComplaintCartonCodes : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.AddColumn<string[]>(
            name: "CartonCodes", table: "RECEIPT_DISCREPANCY_ITEM", type: "text[]", nullable: true);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropColumn(name: "CartonCodes", table: "RECEIPT_DISCREPANCY_ITEM");
}
