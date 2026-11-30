using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FSCM.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RecordComplaintCarton : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "RedeliveryTraceJson",
                table: "QR_LABEL_EVENT",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "BatchQrLabelId",
                table: "RECEIPT_DISCREPANCY_ITEM",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_RECEIPT_DISCREPANCY_ITEM_BatchQrLabelId",
                table: "RECEIPT_DISCREPANCY_ITEM",
                column: "BatchQrLabelId");

            migrationBuilder.AddForeignKey(
                name: "FK_RECEIPT_DISCREPANCY_ITEM_BATCH_QR_LABEL_BatchQrLabelId",
                table: "RECEIPT_DISCREPANCY_ITEM",
                column: "BatchQrLabelId",
                principalTable: "BATCH_QR_LABEL",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "RedeliveryTraceJson",
                table: "QR_LABEL_EVENT");

            migrationBuilder.DropForeignKey(
                name: "FK_RECEIPT_DISCREPANCY_ITEM_BATCH_QR_LABEL_BatchQrLabelId",
                table: "RECEIPT_DISCREPANCY_ITEM");

            migrationBuilder.DropIndex(
                name: "IX_RECEIPT_DISCREPANCY_ITEM_BatchQrLabelId",
                table: "RECEIPT_DISCREPANCY_ITEM");

            migrationBuilder.DropColumn(
                name: "BatchQrLabelId",
                table: "RECEIPT_DISCREPANCY_ITEM");
        }
    }
}
