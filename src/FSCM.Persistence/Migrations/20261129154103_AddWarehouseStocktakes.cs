using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FSCM.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddWarehouseStocktakes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "STOCKTAKE",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OperationId = table.Column<Guid>(type: "uuid", nullable: false),
                    RequestHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Code = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    WarehouseId = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    ReviewedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Note = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    ReviewNote = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    Version = table.Column<int>(type: "integer", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    SnapshotAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    SubmittedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ReviewedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_STOCKTAKE", x => x.Id);
                    table.CheckConstraint("CK_STOCKTAKE_Status", "\"Status\" IN ('Draft','Submitted','Approved','Rejected','Cancelled')");
                    table.ForeignKey(
                        name: "FK_STOCKTAKE_USER_ACCOUNT_CreatedByUserId",
                        column: x => x.CreatedByUserId,
                        principalTable: "USER_ACCOUNT",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_STOCKTAKE_USER_ACCOUNT_ReviewedByUserId",
                        column: x => x.ReviewedByUserId,
                        principalTable: "USER_ACCOUNT",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_STOCKTAKE_WAREHOUSE_WarehouseId",
                        column: x => x.WarehouseId,
                        principalTable: "WAREHOUSE",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "STOCKTAKE_LINE",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    StocktakeId = table.Column<Guid>(type: "uuid", nullable: false),
                    BatchId = table.Column<Guid>(type: "uuid", nullable: false),
                    BatchCode = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Sku = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    ProductName = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    ExpirationDate = table.Column<DateOnly>(type: "date", nullable: false),
                    BalanceVersion = table.Column<int>(type: "integer", nullable: false),
                    BatchVersion = table.Column<int>(type: "integer", nullable: false),
                    SystemQuantity = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    ReservedQuantity = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    LockedQuantity = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    LockFingerprint = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ActualQuantity = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: true),
                    Reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    QrTracked = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_STOCKTAKE_LINE", x => x.Id);
                    table.CheckConstraint("CK_STOCKTAKE_LINE_ActualQuantity", "\"ActualQuantity\" IS NULL OR (\"ActualQuantity\" >= 0 AND TRUNC(\"ActualQuantity\") = \"ActualQuantity\")");
                    table.ForeignKey(
                        name: "FK_STOCKTAKE_LINE_BATCH_BatchId",
                        column: x => x.BatchId,
                        principalTable: "BATCH",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_STOCKTAKE_LINE_STOCKTAKE_StocktakeId",
                        column: x => x.StocktakeId,
                        principalTable: "STOCKTAKE",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "STOCKTAKE_LABEL",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    StocktakeLineId = table.Column<Guid>(type: "uuid", nullable: false),
                    LabelId = table.Column<Guid>(type: "uuid", nullable: false),
                    QrCode = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    Quantity = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    Status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    LabelVersion = table.Column<int>(type: "integer", nullable: false),
                    Counted = table.Column<bool>(type: "boolean", nullable: false),
                    Recoverable = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_STOCKTAKE_LABEL", x => x.Id);
                    table.ForeignKey(
                        name: "FK_STOCKTAKE_LABEL_BATCH_QR_LABEL_LabelId",
                        column: x => x.LabelId,
                        principalTable: "BATCH_QR_LABEL",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_STOCKTAKE_LABEL_STOCKTAKE_LINE_StocktakeLineId",
                        column: x => x.StocktakeLineId,
                        principalTable: "STOCKTAKE_LINE",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_STOCKTAKE_Code",
                table: "STOCKTAKE",
                column: "Code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_STOCKTAKE_CreatedByUserId_OperationId",
                table: "STOCKTAKE",
                columns: new[] { "CreatedByUserId", "OperationId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_STOCKTAKE_ReviewedByUserId",
                table: "STOCKTAKE",
                column: "ReviewedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_STOCKTAKE_WarehouseId_Status_CreatedAt",
                table: "STOCKTAKE",
                columns: new[] { "WarehouseId", "Status", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_STOCKTAKE_LABEL_LabelId",
                table: "STOCKTAKE_LABEL",
                column: "LabelId");

            migrationBuilder.CreateIndex(
                name: "IX_STOCKTAKE_LABEL_StocktakeLineId_LabelId",
                table: "STOCKTAKE_LABEL",
                columns: new[] { "StocktakeLineId", "LabelId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_STOCKTAKE_LINE_BatchId",
                table: "STOCKTAKE_LINE",
                column: "BatchId");

            migrationBuilder.CreateIndex(
                name: "IX_STOCKTAKE_LINE_StocktakeId_BatchId",
                table: "STOCKTAKE_LINE",
                columns: new[] { "StocktakeId", "BatchId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "STOCKTAKE_LABEL");

            migrationBuilder.DropTable(
                name: "STOCKTAKE_LINE");

            migrationBuilder.DropTable(
                name: "STOCKTAKE");
        }
    }
}
