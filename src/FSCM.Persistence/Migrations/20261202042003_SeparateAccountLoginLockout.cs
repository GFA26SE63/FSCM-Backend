using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FSCM.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SeparateAccountLoginLockout : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // System authorization metadata only. Do not provision users or repair role grants.
            migrationBuilder.Sql("""
                INSERT INTO "SYS_SCREEN_API_MAPPING" ("BusinessRole", "ApiCode", "ScreenCode")
                SELECT "BusinessRole", 'api:Users.UnlockLogin', "ScreenCode"
                FROM "SYS_SCREEN_API_MAPPING"
                WHERE "ApiCode" = 'api:Users.UpdateStatus' AND "ScreenCode" = 'users'
                ON CONFLICT ("BusinessRole", "ApiCode", "ScreenCode") DO NOTHING;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            throw new System.NotSupportedException("Forward-only migration. Use a new corrective migration.");
        }
    }
}
