using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FSCM.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddRedemptionBusinessCodes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Code",
                table: "REWARD_REDEMPTION",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.Sql("""
                WITH numbered AS (
                    SELECT "Id", ("CreatedAt" AT TIME ZONE 'Asia/Ho_Chi_Minh')::date AS day,
                        row_number() OVER (
                            PARTITION BY ("CreatedAt" AT TIME ZONE 'Asia/Ho_Chi_Minh')::date
                            ORDER BY "CreatedAt", "Id") AS number
                    FROM "REWARD_REDEMPTION"
                )
                UPDATE "REWARD_REDEMPTION" AS target
                SET "Code" = 'DQ-' || to_char(numbered.day, 'YYYYMMDD') || '-' ||
                    lpad(numbered.number::text, greatest(4, length(numbered.number::text)), '0')
                FROM numbered WHERE target."Id" = numbered."Id";

                INSERT INTO "BUSINESS_DOCUMENT_SEQUENCE" ("DocumentType", "BusinessDate", "LastNumber")
                SELECT 'DQ', ("CreatedAt" AT TIME ZONE 'Asia/Ho_Chi_Minh')::date, count(*)::integer
                FROM "REWARD_REDEMPTION"
                GROUP BY ("CreatedAt" AT TIME ZONE 'Asia/Ho_Chi_Minh')::date
                ON CONFLICT ("DocumentType", "BusinessDate") DO UPDATE
                SET "LastNumber" = greatest("BUSINESS_DOCUMENT_SEQUENCE"."LastNumber", EXCLUDED."LastNumber");
                """);

            migrationBuilder.CreateIndex(
                name: "IX_REWARD_REDEMPTION_Code",
                table: "REWARD_REDEMPTION",
                column: "Code",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_REWARD_REDEMPTION_Code",
                table: "REWARD_REDEMPTION");

            migrationBuilder.DropColumn(
                name: "Code",
                table: "REWARD_REDEMPTION");
        }
    }
}
