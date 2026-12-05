using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FSCM.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class TrackPromotionDrafts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "CampaignMode",
                table: "PROMOTION",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsDraft",
                table: "PROMOTION",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            // A campaign with a creation record and no activation history was saved as a draft.
            migrationBuilder.Sql("""
                UPDATE "PROMOTION" AS promotion
                SET "IsDraft" = TRUE,
                    "CampaignMode" = (
                        SELECT audit."NewValues" ->> 'CampaignMode'
                        FROM "AUDIT_LOG" AS audit
                        WHERE audit."EntityName" = 'Promotion' AND audit."EntityId" = promotion."Id"
                          AND audit."Action" = 'Created'
                          AND audit."NewValues" ->> 'CampaignMode' IN ('PerSku', 'ProductGroup')
                        ORDER BY audit."CreatedAt" DESC, audit."Id"
                        LIMIT 1
                    )
                WHERE promotion."PromotionType" = 'Campaign' AND NOT promotion."IsActive"
                  AND EXISTS (
                      SELECT 1 FROM "AUDIT_LOG" AS audit
                      WHERE audit."EntityName" = 'Promotion' AND audit."EntityId" = promotion."Id"
                        AND audit."Action" = 'Created'
                  )
                  AND NOT EXISTS (
                      SELECT 1 FROM "AUDIT_LOG" AS audit
                      WHERE audit."EntityName" = 'Promotion' AND audit."EntityId" = promotion."Id"
                        AND audit."Action" IN ('Activated', 'Deactivated')
                  );
                """);

            migrationBuilder.AddCheckConstraint(
                name: "CK_PROMOTION_DraftInactive",
                table: "PROMOTION",
                sql: "NOT (\"IsDraft\" AND \"IsActive\")");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_PROMOTION_DraftInactive",
                table: "PROMOTION");

            migrationBuilder.DropColumn(
                name: "CampaignMode",
                table: "PROMOTION");

            migrationBuilder.DropColumn(
                name: "IsDraft",
                table: "PROMOTION");
        }
    }
}
