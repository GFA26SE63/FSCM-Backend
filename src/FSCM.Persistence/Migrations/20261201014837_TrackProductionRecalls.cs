using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FSCM.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class TrackProductionRecalls : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "PRODUCTION_RECALL",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ProductionBatchId = table.Column<Guid>(type: "uuid", nullable: false),
                    Reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    OpenedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    OpenedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ClosedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    ClosedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PRODUCTION_RECALL", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PRODUCTION_RECALL_FACTORY_PRODUCTION_BATCH_ProductionBatchId",
                        column: x => x.ProductionBatchId,
                        principalTable: "FACTORY_PRODUCTION_BATCH",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PRODUCTION_RECALL_USER_ACCOUNT_ClosedByUserId",
                        column: x => x.ClosedByUserId,
                        principalTable: "USER_ACCOUNT",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PRODUCTION_RECALL_USER_ACCOUNT_OpenedByUserId",
                        column: x => x.OpenedByUserId,
                        principalTable: "USER_ACCOUNT",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "PRODUCTION_RECALL_TARGET",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CaseId = table.Column<Guid>(type: "uuid", nullable: false),
                    LabelId = table.Column<Guid>(type: "uuid", nullable: false),
                    BatchId = table.Column<Guid>(type: "uuid", nullable: false),
                    WarehouseId = table.Column<Guid>(type: "uuid", nullable: false),
                    SalesOrderId = table.Column<Guid>(type: "uuid", nullable: true),
                    RootQrCode = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    QrCode = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    LabelStatus = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    Quantity = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    Superseded = table.Column<bool>(type: "boolean", nullable: false),
                    AssignedToUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    Outcome = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    OutcomeNote = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    EvidenceReference = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    DocumentReference = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                    ResolvedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    ResolvedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PRODUCTION_RECALL_TARGET", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PRODUCTION_RECALL_TARGET_BATCH_BatchId",
                        column: x => x.BatchId,
                        principalTable: "BATCH",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PRODUCTION_RECALL_TARGET_BATCH_QR_LABEL_LabelId",
                        column: x => x.LabelId,
                        principalTable: "BATCH_QR_LABEL",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PRODUCTION_RECALL_TARGET_PRODUCTION_RECALL_CaseId",
                        column: x => x.CaseId,
                        principalTable: "PRODUCTION_RECALL",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PRODUCTION_RECALL_TARGET_SALES_ORDER_SalesOrderId",
                        column: x => x.SalesOrderId,
                        principalTable: "SALES_ORDER",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PRODUCTION_RECALL_TARGET_USER_ACCOUNT_AssignedToUserId",
                        column: x => x.AssignedToUserId,
                        principalTable: "USER_ACCOUNT",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PRODUCTION_RECALL_TARGET_USER_ACCOUNT_ResolvedByUserId",
                        column: x => x.ResolvedByUserId,
                        principalTable: "USER_ACCOUNT",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PRODUCTION_RECALL_TARGET_WAREHOUSE_WarehouseId",
                        column: x => x.WarehouseId,
                        principalTable: "WAREHOUSE",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PRODUCTION_RECALL_ClosedByUserId",
                table: "PRODUCTION_RECALL",
                column: "ClosedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_PRODUCTION_RECALL_OpenedByUserId",
                table: "PRODUCTION_RECALL",
                column: "OpenedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_PRODUCTION_RECALL_ProductionBatchId",
                table: "PRODUCTION_RECALL",
                column: "ProductionBatchId",
                unique: true,
                filter: "\"ClosedAt\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_PRODUCTION_RECALL_TARGET_AssignedToUserId",
                table: "PRODUCTION_RECALL_TARGET",
                column: "AssignedToUserId");

            migrationBuilder.CreateIndex(
                name: "IX_PRODUCTION_RECALL_TARGET_BatchId",
                table: "PRODUCTION_RECALL_TARGET",
                column: "BatchId");

            migrationBuilder.CreateIndex(
                name: "IX_PRODUCTION_RECALL_TARGET_CaseId_LabelId",
                table: "PRODUCTION_RECALL_TARGET",
                columns: new[] { "CaseId", "LabelId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PRODUCTION_RECALL_TARGET_LabelId",
                table: "PRODUCTION_RECALL_TARGET",
                column: "LabelId");

            migrationBuilder.CreateIndex(
                name: "IX_PRODUCTION_RECALL_TARGET_ResolvedByUserId",
                table: "PRODUCTION_RECALL_TARGET",
                column: "ResolvedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_PRODUCTION_RECALL_TARGET_SalesOrderId",
                table: "PRODUCTION_RECALL_TARGET",
                column: "SalesOrderId");

            migrationBuilder.CreateIndex(
                name: "IX_PRODUCTION_RECALL_TARGET_WarehouseId",
                table: "PRODUCTION_RECALL_TARGET",
                column: "WarehouseId");
            migrationBuilder.Sql("""
                INSERT INTO "SYS_SCREEN_API_MAPPING" ("BusinessRole", "ApiCode", "ScreenCode")
                SELECT profile, 'api:ProductionRecalls.' || action, 'warehouse-trace'
                FROM unnest(ARRAY['Admin','Operator']) profile
                CROSS JOIN unnest(ARRAY['List','Get','Create','Refresh','Assign','Resolve','Close']) action
                ON CONFLICT DO NOTHING;

                INSERT INTO "SYS_ROLE_PERMISSION" ("Id", "RoleId", "PermissionKey", "CreatedAt")
                SELECT gen_random_uuid(), r."Id", permission, now()
                FROM "SYS_ROLE" r
                CROSS JOIN unnest(ARRAY['warehouse-trace','api:FactoryTraceability.Trace','api:ProductionRecalls.List','api:ProductionRecalls.Get',
                    'api:ProductionRecalls.Create','api:ProductionRecalls.Refresh','api:ProductionRecalls.Assign',
                    'api:ProductionRecalls.Resolve','api:ProductionRecalls.Close']) permission
                WHERE r."BaseRole" IN ('Admin','Operator') AND r."IsSystem" = TRUE
                ON CONFLICT DO NOTHING;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DELETE FROM "SYS_ROLE_PERMISSION" WHERE "PermissionKey" LIKE 'api:ProductionRecalls.%';
                DELETE FROM "SYS_SCREEN_API_MAPPING" WHERE "ApiCode" LIKE 'api:ProductionRecalls.%';
                """);

            migrationBuilder.DropTable(
                name: "PRODUCTION_RECALL_TARGET");

            migrationBuilder.DropTable(
                name: "PRODUCTION_RECALL");
        }
    }
}
