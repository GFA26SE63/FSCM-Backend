using FSCM.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace FSCM.Persistence.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261130090000_MapSalesStorefrontImage")]
public sealed class MapSalesStorefrontImage : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        INSERT INTO "SYS_SCREEN_API_MAPPING" ("BusinessRole", "ApiCode", "ScreenCode")
        VALUES ('Sales', 'api:Retailers.SetStorefrontImage', 'mobile-sales-declare'),
               ('Sales', 'api:Retailers.SetStorefrontImage', 'mobile-sales-declarations')
        ON CONFLICT ("BusinessRole", "ApiCode", "ScreenCode") DO NOTHING;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Screen mapping is forward-only.");
}
