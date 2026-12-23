using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Inventory.Migrations
{
    /// <inheritdoc />
    public partial class AddFifoLayers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "valuation_method",
                schema: "inventory",
                table: "inventory_settings",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "moving_average");

            migrationBuilder.CreateTable(
                name: "inventory_cost_layers",
                schema: "inventory",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    warehouse_id = table.Column<Guid>(type: "uuid", nullable: false),
                    storage_location_id = table.Column<Guid>(type: "uuid", nullable: true),
                    lot_id = table.Column<Guid>(type: "uuid", nullable: true),
                    serial_id = table.Column<Guid>(type: "uuid", nullable: true),
                    stock_status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    ownership = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    owner_party_id = table.Column<Guid>(type: "uuid", nullable: true),
                    source_ledger_entry_id = table.Column<Guid>(type: "uuid", nullable: true),
                    source_line_number = table.Column<int>(type: "integer", nullable: true),
                    original_quantity = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    remaining_quantity = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    unit_cost = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    original_value = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    remaining_value = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    received_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_inventory_cost_layers", x => x.id);
                    table.CheckConstraint("ck_inventory_cost_layers_original_quantity", "original_quantity > 0");
                    table.CheckConstraint("ck_inventory_cost_layers_original_value", "original_value >= 0");
                    table.CheckConstraint("ck_inventory_cost_layers_remaining_quantity", "remaining_quantity >= 0 AND remaining_quantity <= original_quantity");
                    table.CheckConstraint("ck_inventory_cost_layers_remaining_value", "remaining_value >= 0");
                    table.ForeignKey(
                        name: "fk_inventory_cost_layers_stock_ledger_entries_source_ledger_entr~",
                        column: x => x.source_ledger_entry_id,
                        principalSchema: "inventory",
                        principalTable: "stock_ledger_entries",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "inventory_cost_layer_allocations",
                schema: "inventory",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    layer_id = table.Column<Guid>(type: "uuid", nullable: false),
                    issue_ledger_entry_id = table.Column<Guid>(type: "uuid", nullable: true),
                    issue_line_number = table.Column<int>(type: "integer", nullable: true),
                    quantity = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    unit_cost = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    value = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_inventory_cost_layer_allocations", x => x.id);
                    table.ForeignKey(
                        name: "fk_inventory_cost_layer_allocations_inventory_cost_layers_laye~",
                        column: x => x.layer_id,
                        principalSchema: "inventory",
                        principalTable: "inventory_cost_layers",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_inventory_cost_layer_allocations_stock_ledger_entries_issue_l~",
                        column: x => x.issue_ledger_entry_id,
                        principalSchema: "inventory",
                        principalTable: "stock_ledger_entries",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_inventory_cost_layer_allocations_issue_ledger_entry_id",
                schema: "inventory",
                table: "inventory_cost_layer_allocations",
                column: "issue_ledger_entry_id");

            migrationBuilder.CreateIndex(
                name: "ix_inventory_cost_layer_allocations_layer_id",
                schema: "inventory",
                table: "inventory_cost_layer_allocations",
                column: "layer_id");

            migrationBuilder.CreateIndex(
                name: "ix_inventory_cost_layer_allocations_tenant_id_issue_ledger_ent~",
                schema: "inventory",
                table: "inventory_cost_layer_allocations",
                columns: new[] { "tenant_id", "issue_ledger_entry_id" });

            migrationBuilder.CreateIndex(
                name: "ix_inventory_cost_layer_allocations_tenant_id_layer_id",
                schema: "inventory",
                table: "inventory_cost_layer_allocations",
                columns: new[] { "tenant_id", "layer_id" });

            migrationBuilder.CreateIndex(
                name: "ix_inventory_cost_layers_source_ledger_entry_id",
                schema: "inventory",
                table: "inventory_cost_layers",
                column: "source_ledger_entry_id");

            migrationBuilder.CreateIndex(
                name: "ix_inventory_cost_layers_tenant_id_legal_entity_id_item_id_rec~",
                schema: "inventory",
                table: "inventory_cost_layers",
                columns: new[] { "tenant_id", "legal_entity_id", "item_id", "received_at" });

            migrationBuilder.CreateIndex(
                name: "ix_inventory_cost_layers_tenant_id_legal_entity_id_item_id_war~",
                schema: "inventory",
                table: "inventory_cost_layers",
                columns: new[] { "tenant_id", "legal_entity_id", "item_id", "warehouse_id", "storage_location_id", "lot_id", "serial_id", "stock_status", "ownership", "owner_party_id", "remaining_quantity" });

            migrationBuilder.CreateIndex(
                name: "ix_inventory_cost_layers_tenant_id_source_ledger_entry_id_sour~",
                schema: "inventory",
                table: "inventory_cost_layers",
                columns: new[] { "tenant_id", "source_ledger_entry_id", "source_line_number" },
                unique: true,
                filter: "source_ledger_entry_id IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "inventory_cost_layer_allocations",
                schema: "inventory");

            migrationBuilder.DropTable(
                name: "inventory_cost_layers",
                schema: "inventory");

            migrationBuilder.DropColumn(
                name: "valuation_method",
                schema: "inventory",
                table: "inventory_settings");
        }
    }
}
