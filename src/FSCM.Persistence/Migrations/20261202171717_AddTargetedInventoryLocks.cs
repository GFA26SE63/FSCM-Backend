using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FSCM.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddTargetedInventoryLocks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "PalletId",
                table: "INVENTORY_LOCK",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "PalletLockGroupId",
                table: "INVENTORY_LOCK",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TargetCode",
                table: "INVENTORY_LOCK",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "InventoryLockId",
                table: "BATCH_QR_LABEL",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_INVENTORY_LOCK_PalletId",
                table: "INVENTORY_LOCK",
                column: "PalletId");

            migrationBuilder.CreateIndex(
                name: "IX_INVENTORY_LOCK_PalletLockGroupId",
                table: "INVENTORY_LOCK",
                column: "PalletLockGroupId");

            migrationBuilder.CreateIndex(
                name: "IX_BATCH_QR_LABEL_InventoryLockId",
                table: "BATCH_QR_LABEL",
                column: "InventoryLockId");

            migrationBuilder.AddForeignKey(
                name: "FK_BATCH_QR_LABEL_INVENTORY_LOCK_InventoryLockId",
                table: "BATCH_QR_LABEL",
                column: "InventoryLockId",
                principalTable: "INVENTORY_LOCK",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_INVENTORY_LOCK_WAREHOUSE_PALLET_PalletId",
                table: "INVENTORY_LOCK",
                column: "PalletId",
                principalTable: "WAREHOUSE_PALLET",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_BATCH_QR_LABEL_INVENTORY_LOCK_InventoryLockId",
                table: "BATCH_QR_LABEL");

            migrationBuilder.DropForeignKey(
                name: "FK_INVENTORY_LOCK_WAREHOUSE_PALLET_PalletId",
                table: "INVENTORY_LOCK");

            migrationBuilder.DropIndex(
                name: "IX_INVENTORY_LOCK_PalletId",
                table: "INVENTORY_LOCK");

            migrationBuilder.DropIndex(
                name: "IX_INVENTORY_LOCK_PalletLockGroupId",
                table: "INVENTORY_LOCK");

            migrationBuilder.DropIndex(
                name: "IX_BATCH_QR_LABEL_InventoryLockId",
                table: "BATCH_QR_LABEL");

            migrationBuilder.DropColumn(
                name: "PalletId",
                table: "INVENTORY_LOCK");

            migrationBuilder.DropColumn(
                name: "PalletLockGroupId",
                table: "INVENTORY_LOCK");

            migrationBuilder.DropColumn(
                name: "TargetCode",
                table: "INVENTORY_LOCK");

            migrationBuilder.DropColumn(
                name: "InventoryLockId",
                table: "BATCH_QR_LABEL");
        }
    }
}
