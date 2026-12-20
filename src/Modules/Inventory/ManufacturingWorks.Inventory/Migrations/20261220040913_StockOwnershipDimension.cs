using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Inventory.Migrations
{
    /// <inheritdoc />
    public partial class StockOwnershipDimension : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_stock_valuations_tenant_id_legal_entity_id_item_id",
                schema: "inventory",
                table: "stock_valuations");

            migrationBuilder.DropIndex(
                name: "ix_stock_ledger_entries_stock_key",
                schema: "inventory",
                table: "stock_ledger_entries");

            migrationBuilder.DropIndex(
                name: "ix_stock_balances_tenant_id_legal_entity_id_item_id_warehouse_~",
                schema: "inventory",
                table: "stock_balances");

            migrationBuilder.AddColumn<Guid>(
                name: "owner_party_id",
                schema: "inventory",
                table: "stock_valuations",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ownership",
                schema: "inventory",
                table: "stock_valuations",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "owned");

            migrationBuilder.AddColumn<Guid>(
                name: "owner_party_id",
                schema: "inventory",
                table: "stock_ledger_entries",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ownership",
                schema: "inventory",
                table: "stock_ledger_entries",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "owned");

            migrationBuilder.AddColumn<Guid>(
                name: "owner_party_id",
                schema: "inventory",
                table: "stock_balances",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ownership",
                schema: "inventory",
                table: "stock_balances",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "owned");

            migrationBuilder.CreateIndex(
                name: "ix_stock_valuations_tenant_id_legal_entity_id_item_id_ownershi~",
                schema: "inventory",
                table: "stock_valuations",
                columns: new[] { "tenant_id", "legal_entity_id", "item_id", "ownership", "owner_party_id" },
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "ix_stock_ledger_entries_stock_key",
                schema: "inventory",
                table: "stock_ledger_entries",
                columns: new[] { "tenant_id", "legal_entity_id", "item_id", "warehouse_id", "storage_location_id", "lot_id", "serial_id", "stock_status", "ownership", "owner_party_id" });

            migrationBuilder.CreateIndex(
                name: "ix_stock_balances_tenant_id_legal_entity_id_item_id_warehouse_~",
                schema: "inventory",
                table: "stock_balances",
                columns: new[] { "tenant_id", "legal_entity_id", "item_id", "warehouse_id", "storage_location_id", "lot_id", "serial_id", "stock_status", "ownership", "owner_party_id" },
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_stock_valuations_tenant_id_legal_entity_id_item_id_ownershi~",
                schema: "inventory",
                table: "stock_valuations");

            migrationBuilder.DropIndex(
                name: "ix_stock_ledger_entries_stock_key",
                schema: "inventory",
                table: "stock_ledger_entries");

            migrationBuilder.DropIndex(
                name: "ix_stock_balances_tenant_id_legal_entity_id_item_id_warehouse_~",
                schema: "inventory",
                table: "stock_balances");

            migrationBuilder.DropColumn(
                name: "owner_party_id",
                schema: "inventory",
                table: "stock_valuations");

            migrationBuilder.DropColumn(
                name: "ownership",
                schema: "inventory",
                table: "stock_valuations");

            migrationBuilder.DropColumn(
                name: "owner_party_id",
                schema: "inventory",
                table: "stock_ledger_entries");

            migrationBuilder.DropColumn(
                name: "ownership",
                schema: "inventory",
                table: "stock_ledger_entries");

            migrationBuilder.DropColumn(
                name: "owner_party_id",
                schema: "inventory",
                table: "stock_balances");

            migrationBuilder.DropColumn(
                name: "ownership",
                schema: "inventory",
                table: "stock_balances");

            migrationBuilder.CreateIndex(
                name: "ix_stock_valuations_tenant_id_legal_entity_id_item_id",
                schema: "inventory",
                table: "stock_valuations",
                columns: new[] { "tenant_id", "legal_entity_id", "item_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_stock_ledger_entries_stock_key",
                schema: "inventory",
                table: "stock_ledger_entries",
                columns: new[] { "tenant_id", "legal_entity_id", "item_id", "warehouse_id", "storage_location_id", "lot_id", "serial_id", "stock_status" });

            migrationBuilder.CreateIndex(
                name: "ix_stock_balances_tenant_id_legal_entity_id_item_id_warehouse_~",
                schema: "inventory",
                table: "stock_balances",
                columns: new[] { "tenant_id", "legal_entity_id", "item_id", "warehouse_id", "storage_location_id", "lot_id", "serial_id", "stock_status" },
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);
        }
    }
}
