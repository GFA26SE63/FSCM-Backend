using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FSCM.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ProductionPlanReviewHistory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ModifiedAt",
                table: "PRODUCTION_PLAN_LINE",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ModifiedBy",
                table: "PRODUCTION_PLAN_LINE",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "PublishedCartons",
                table: "PRODUCTION_PLAN_LINE",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "Recalculated",
                table: "PRODUCTION_PLAN_LINE",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "PublishedAt",
                table: "PRODUCTION_PLAN",
                type: "timestamp with time zone",
                nullable: true);

            // Superseded can mean a discarded draft or a former publication. Only
            // recover a date when the old workflow proves that it was published.
            migrationBuilder.Sql("""
                UPDATE "PRODUCTION_PLAN"
                SET "PublishedAt" = COALESCE("ReviewedAt", "CreatedAt")
                WHERE "Status" = 'Published' OR ("Status" = 'Superseded' AND (
                    "ReviewedAt" IS NOT NULL OR ("CreatedByUserId" IS NULL AND "CreatedBy" = 'Hệ thống'
                        AND NOT "Blocked" AND cardinality("Warnings") = 0)));

                -- Never skip an ambiguous superseded run to assume that an older
                -- publication was still in force. A monthly publication owns all pairs.
                WITH baseline AS (
                    SELECT DISTINCT ON (m."PlanId", m."Month")
                        m."PlanId", m."Month", q."Id" AS source, q."PublishedAt"
                    FROM (SELECT DISTINCT "PlanId", "Month" FROM "PRODUCTION_PLAN_LINE") m
                    JOIN "PRODUCTION_PLAN" p ON p."Id" = m."PlanId"
                    JOIN "PRODUCTION_PLAN" q ON m."Month" BETWEEN q."StartDate" AND q."EndDate"
                        AND COALESCE(q."PublishedAt", q."CreatedAt") < p."CreatedAt"
                        AND (q."PublishedAt" IS NOT NULL OR (
                            q."Status" = 'Superseded' AND NOT q."Blocked" AND cardinality(q."Warnings") = 0
                            AND NOT (p."Status" = 'Pending' AND p."Period" = q."Period")))
                    ORDER BY m."PlanId", m."Month", q."Period" = 'month' DESC, q."Revision" DESC
                )
                UPDATE "PRODUCTION_PLAN_LINE" l
                SET "PublishedCartons" = COALESCE((
                    SELECT old."PlannedCartons" FROM "PRODUCTION_PLAN_LINE" old
                    WHERE old."PlanId" = b.source AND old."Month" = l."Month"
                        AND old."ProductId" = l."ProductId" AND old."WarehouseId" = l."WarehouseId"
                ), 0)
                FROM baseline b
                WHERE b."PublishedAt" IS NOT NULL AND l."PlanId" = b."PlanId" AND l."Month" = b."Month";

                -- Walk in revision order to carry the actual editor across untouched
                -- rows. A rejected revision cannot be the parent of an adjustment.
                DO $audit$
                DECLARE edit record;
                BEGIN
                    FOR edit IN
                        SELECT p."Id", p."CreatedAt", p."CreatedBy", p."AlgorithmVersion", q."Id" AS source
                        FROM "PRODUCTION_PLAN" p JOIN "PRODUCTION_PLAN" q
                            ON q."Period" = p."Period" AND q."StartDate" = p."StartDate"
                            AND q."Revision" = p."Revision" - 1 AND q."Status" <> 'Rejected'
                        WHERE p."Reason" IS NOT NULL ORDER BY p."Revision"
                    LOOP
                        UPDATE "PRODUCTION_PLAN_LINE" l
                        SET "ModifiedAt" = CASE WHEN l."PlannedCartons" <> old."PlannedCartons"
                                THEN edit."CreatedAt" ELSE old."ModifiedAt" END,
                            "ModifiedBy" = CASE WHEN l."PlannedCartons" <> old."PlannedCartons"
                                THEN edit."CreatedBy" ELSE old."ModifiedBy" END,
                            "Recalculated" = CASE WHEN l."PlannedCartons" <> old."PlannedCartons"
                                THEN edit."AlgorithmVersion" = 2 AND l."AnalysisJson" IS NOT NULL
                                    AND l."AnalysisJson" #>> '{Supply,FixedProduction}' IS NULL
                                ELSE old."Recalculated" END
                        FROM "PRODUCTION_PLAN_LINE" old
                        WHERE l."PlanId" = edit."Id" AND l."PreviousCartons" IS NOT NULL
                            AND old."PlanId" = edit.source AND old."Month" = l."Month"
                            AND old."ProductId" = l."ProductId" AND old."WarehouseId" = l."WarehouseId";
                    END LOOP;
                END $audit$;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ModifiedAt",
                table: "PRODUCTION_PLAN_LINE");

            migrationBuilder.DropColumn(
                name: "ModifiedBy",
                table: "PRODUCTION_PLAN_LINE");

            migrationBuilder.DropColumn(
                name: "PublishedCartons",
                table: "PRODUCTION_PLAN_LINE");

            migrationBuilder.DropColumn(
                name: "Recalculated",
                table: "PRODUCTION_PLAN_LINE");

            migrationBuilder.DropColumn(
                name: "PublishedAt",
                table: "PRODUCTION_PLAN");
        }
    }
}
