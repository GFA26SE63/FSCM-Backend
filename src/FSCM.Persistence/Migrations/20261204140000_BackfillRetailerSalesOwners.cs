using FSCM.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace FSCM.Persistence.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261204140000_BackfillRetailerSalesOwners")]
public sealed class BackfillRetailerSalesOwners : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        WITH assigned AS (
            UPDATE "RETAILER_SALES_ASSIGNMENT" a
            SET "ResponsibleSalesUserId" = r."DeclaredByUserId"
            FROM "RETAILER" r, "USER_ACCOUNT" u, "SALES_GROUP_MEMBER" m, "SALES_GROUP" g
            WHERE a."RetailerId" = r."Id" AND a."IsActive" AND a."ResponsibleSalesUserId" IS NULL
              AND r."Status" IN ('Active', 'Inactive', 'Locked') AND r."ReviewedAt" IS NOT NULL
              AND u."Id" = r."DeclaredByUserId" AND u."Role" = 'Sales' AND u."IsActive"
              AND m."UserAccountId" = u."Id" AND m."SalesGroupId" = a."SalesGroupId"
              AND m."IsActive" AND m."AssignedAt" <= r."ReviewedAt"
              AND g."Id" = a."SalesGroupId" AND g."IsActive" AND g."RegionId" = r."RegionId"
              AND NOT EXISTS (SELECT 1 FROM "RETAILER_SALES_ASSIGNMENT" old
                              WHERE old."RetailerId" = r."Id" AND old."Id" <> a."Id")
              AND NOT EXISTS (SELECT 1 FROM "AUDIT_LOG" log WHERE log."EntityName" = 'Retailer'
                              AND log."EntityId" = r."Id" AND log."Action" = 'RetailerSalesOwnerChanged')
            RETURNING a."RetailerId", a."ResponsibleSalesUserId"
        )
        INSERT INTO "AUDIT_LOG" ("Id", "UserAccountId", "EntityName", "EntityId", "Action", "OldValues", "NewValues", "Reason", "CreatedAt")
        SELECT gen_random_uuid(), NULL, 'Retailer', "RetailerId", 'RetailerSalesOwnerChanged',
               jsonb_build_object('salesUserId', NULL), jsonb_build_object('salesUserId', "ResponsibleSalesUserId"),
               'Backfill original Sales owner', CURRENT_TIMESTAMP FROM assigned;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) { }
}
